using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.Storage;

namespace Yextly.Vardhall.Hub.Reading;

/// <param name="Source">The container, without saying its address.</param>
/// <param name="Plugin">The id of the plugin. Empty for the container itself.</param>
/// <param name="Question">What was asked, such as "builds".</param>
internal readonly record struct AnswerKey(string Source, string Plugin, string Question);

/// <param name="ConfirmedAt">When the source last said that it is current.</param>
/// <param name="ValidUntil">Until then the plugin is not asked.</param>
/// <param name="Content">The messages of the plugin, compressed.</param>
internal sealed record StoredAnswer(DateTimeOffset ConfirmedAt, DateTimeOffset ValidUntil, byte[] Content);

/// <summary>Where the answers of all the plugins are kept.</summary>
internal interface IAnswerStore
{
    Task<StoredAnswer?> FindAsync(AnswerKey key, CancellationToken cancellationToken);

    /// <summary>Keeps the newer one, when another copy of Vardhall was faster.</summary>
    /// <param name="replacesNewer">The time does not say which answer is the newer one, so this one is kept in any case.</param>
    Task SaveAsync(AnswerKey key, StoredAnswer answer, DateTimeOffset now, bool replacesNewer, CancellationToken cancellationToken);
}

/// <summary>For a test installation, which has no database.</summary>
internal sealed class MemoryAnswerStore : IAnswerStore
{
    private readonly ConcurrentDictionary<AnswerKey, StoredAnswer> _answers = [];

    public Task<StoredAnswer?> FindAsync(AnswerKey key, CancellationToken cancellationToken) => Task.FromResult(_answers.GetValueOrDefault(key));

    public Task SaveAsync(AnswerKey key, StoredAnswer answer, DateTimeOffset now, bool replacesNewer, CancellationToken cancellationToken)
    {
        _answers[key] = answer;
        return Task.CompletedTask;
    }
}

/// <summary>Survives a restart, and is the same for every copy of Vardhall.</summary>
internal sealed class DatabaseAnswerStore(IServiceScopeFactory scopes) : IAnswerStore
{
    /// <summary>Changes when a new version cannot read what this one wrote.</summary>
    public const int Format = 1;

    /// <summary>After this time without a newer one, nobody needs the answer any more.</summary>
    public static readonly TimeSpan UnusedLimit = TimeSpan.FromDays(90);

    public async Task<StoredAnswer?> FindAsync(AnswerKey key, CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            return await scope.ServiceProvider.GetRequiredService<VardhallDbContext>().PluginAnswers
                .Where(x => (x.Source == key.Source) && (x.Plugin == key.Plugin) && (x.Question == key.Question) && (x.Format == Format))
                .Select(x => new StoredAnswer(x.ConfirmedAt, x.ValidUntil, x.Content))
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
        }
    }

    public async Task SaveAsync(AnswerKey key, StoredAnswer answer, DateTimeOffset now, bool replacesNewer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(answer);

        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            // One step, because another copy of Vardhall can write the same answer. One from the future comes from a wrong clock
            await scope.ServiceProvider.GetRequiredService<VardhallDbContext>().Database.ExecuteSqlAsync(
                $"""
                INSERT INTO plugin_answers ("Source", "Plugin", "Question", "Format", "ConfirmedAt", "ValidUntil", "Content")
                VALUES ({key.Source}, {key.Plugin}, {key.Question}, {Format}, {answer.ConfirmedAt}, {answer.ValidUntil}, {answer.Content})
                ON CONFLICT ("Source", "Plugin", "Question") DO UPDATE
                SET "Format" = excluded."Format", "ConfirmedAt" = excluded."ConfirmedAt", "ValidUntil" = excluded."ValidUntil", "Content" = excluded."Content"
                WHERE {replacesNewer} OR plugin_answers."ConfirmedAt" <= excluded."ConfirmedAt" OR plugin_answers."ConfirmedAt" > {now} OR plugin_answers."Format" <> excluded."Format"
                """,
                cancellationToken).ConfigureAwait(false);
        }
    }
}
