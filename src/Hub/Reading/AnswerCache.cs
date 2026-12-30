using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using Google.Protobuf;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Web.Client.Contracts;
using V1 = Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Hub.Reading;

/// <summary>A question to a plugin, and how to understand the answer.</summary>
internal sealed record Question<TPart, T>
    where TPart : IMessage<TPart>
{
    public required AnswerKey Key { get; init; }

    /// <summary>What else was in the question. Only who asks the same waits for the same answer, but the last answer is kept for all of them.</summary>
    public string Details { get; init; } = "";

    /// <summary>The last answer was for other details. So it only counts when the plugin fails.</summary>
    public bool IsChanged { get; init; }

    /// <summary>The time of an answer does not say which one is newer.</summary>
    public bool ReplacesNewer { get; init; }

    public required MessageParser<TPart> Parser { get; init; }

    /// <summary>Turns a complete answer into what the pages are made of. Fails when it makes no sense.</summary>
    public required Func<IReadOnlyList<TPart>, T> Create { get; init; }

    /// <summary>Finds why a source of the plugin could not be read, although there is an answer.</summary>
    public Func<TPart, PluginFailure?> FindCause { get; init; } = _ => null;

    /// <exception cref="PluginFailureException">There is no complete answer that makes sense.</exception>
    public required Func<CancellationToken, Task<PluginReply<TPart, T>>> AskAsync { get; init; }
}

/// <param name="Parts">What the plugin sent.</param>
/// <param name="Content">What it means.</param>
/// <param name="ConfirmedAt">When its source last said that this is current. Null for now.</param>
/// <param name="ValidFor">How long it does not have to be asked again.</param>
internal sealed record PluginReply<TPart, T>(IReadOnlyList<TPart> Parts, T Content, DateTimeOffset? ConfirmedAt, TimeSpan ValidFor)
{
    public static PluginReply<TPart, T> Create(IReadOnlyList<TPart> parts, T content, V1.Validity? validity) =>
        new(parts, content, validity?.ConfirmedAt?.ToDateTimeOffset(), validity?.ValidFor?.ToTimeSpan() ?? TimeSpan.Zero);
}

/// <param name="Answer">The last complete one. Null when there never was one.</param>
/// <param name="Failure">Why it is not current, for people. Null when it is.</param>
/// <param name="Causes">Why the sources of the plugin could not be read, for administrators.</param>
internal readonly record struct CachedAnswer<T>(Dated<T>? Answer, string? Failure, IReadOnlyList<PluginFailure> Causes);

/// <summary>Asks a plugin only when its last answer is not valid any more, and keeps that answer when the plugin fails.</summary>
internal sealed partial class AnswerCache(IAnswerStore store, TimeProvider clock, IHostApplicationLifetime lifetime, ILogger<AnswerCache> logger)
{
    /// <summary>A plugin that says more is wrong, or its answer would never be corrected.</summary>
    public static readonly TimeSpan MaximumValidity = TimeSpan.FromDays(30);

    /// <summary>Between two copies of Vardhall.</summary>
    private static readonly TimeSpan _clockDifference = TimeSpan.FromMinutes(5);

    private readonly Lock _lock = new();
    private readonly Dictionary<(AnswerKey Key, string Details), Task> _running = [];

    /// <summary>Who asks the same at the same time waits for the same answer.</summary>
    /// <param name="question">What to ask.</param>
    /// <param name="refusal">Why the plugin cannot be asked now. Null when it can.</param>
    /// <param name="cancellationToken">Stops only the waiting, because others can wait too.</param>
    public Task<CachedAnswer<T>> GetAsync<TPart, T>(Question<TPart, T> question, string? refusal, CancellationToken cancellationToken)
        where TPart : IMessage<TPart>
    {
        ArgumentNullException.ThrowIfNull(question);

        lock (_lock)
        {
            if (!_running.TryGetValue((question.Key, question.Details), out var running))
            {
                running = Task.Run(() => RunAsync(question, refusal, lifetime.ApplicationStopping), CancellationToken.None);
                _running.Add((question.Key, question.Details), running);
            }

            return ((Task<CachedAnswer<T>>)running).WaitAsync(cancellationToken);
        }
    }

    private async Task<CachedAnswer<T>> RunAsync<TPart, T>(Question<TPart, T> question, string? refusal, CancellationToken cancellationToken)
        where TPart : IMessage<TPart>
    {
        try
        {
            var stored = await FindAsync(question.Key, cancellationToken).ConfigureAwait(false);
            if (!question.IsChanged && IsValid(stored) && (Read(question, stored) is { } valid))
            {
                return new CachedAnswer<T>(valid.Answer, null, valid.Causes);
            }

            if (refusal != null)
            {
                return new CachedAnswer<T>(Read(question, stored)?.Answer, refusal, []);
            }

            try
            {
                // What changes while the plugin answers can be missing in the answer
                var askedAt = clock.GetUtcNow();
                var reply = await question.AskAsync(cancellationToken).ConfigureAwait(false);
                return new CachedAnswer<T>(await SaveAsync(question, reply, askedAt, cancellationToken).ConfigureAwait(false), null, FindCauses(question, reply.Parts));
            }
            catch (PluginFailureException ex)
            {
                return new CachedAnswer<T>(Read(question, stored)?.Answer, ex.Message, ex.Cause is { } cause ? [cause] : []);
            }
        }
        finally
        {
            lock (_lock)
            {
                _running.Remove((question.Key, question.Details));
            }
        }
    }

    // Another copy of Vardhall, or this one before a correction, can have written it with a clock that was wrong
    private bool IsValid([NotNullWhen(true)] StoredAnswer? stored)
    {
        var now = clock.GetUtcNow();
        return (stored != null) && (stored.ValidUntil > now) && (stored.ValidUntil <= now + MaximumValidity) && (stored.ConfirmedAt <= now + _clockDifference);
    }

    private async Task<StoredAnswer?> FindAsync(AnswerKey key, CancellationToken cancellationToken)
    {
        try
        {
            return await store.FindAsync(key, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (SignInSetup.IsFromDatabase(ex))
        {
            LogNotRead(ex);
            return null;
        }
    }

    /// <returns>Null when there is none, or it cannot be used.</returns>
    private (Dated<T> Answer, IReadOnlyList<PluginFailure> Causes)? Read<TPart, T>(Question<TPart, T> question, StoredAnswer? stored)
        where TPart : IMessage<TPart>
    {
        var now = clock.GetUtcNow();
        // Nobody can say how old an answer from the future is
        if ((stored == null) || (stored.ConfirmedAt > now + _clockDifference))
        {
            return null;
        }

        try
        {
            var parts = Unpack(question.Parser, stored.Content);
            return (new Dated<T>(question.Create(parts), stored.ConfirmedAt < now ? stored.ConfirmedAt : now), FindCauses(question, parts));
        }
        catch (Exception ex) when (ex is InvalidProtocolBufferException or InvalidDataException or InvalidOperationException or FormatException or KeyNotFoundException or ArgumentException)
        {
            LogNotUnderstood(question.Key.Question, ex.GetType().Name);
            return null;
        }
    }

    private static List<PluginFailure> FindCauses<TPart, T>(Question<TPart, T> question, IReadOnlyList<TPart> parts)
        where TPart : IMessage<TPart> => [.. parts.Select(question.FindCause).OfType<PluginFailure>()];

    private async Task<Dated<T>> SaveAsync<TPart, T>(Question<TPart, T> question, PluginReply<TPart, T> reply, DateTimeOffset askedAt, CancellationToken cancellationToken)
        where TPart : IMessage<TPart>
    {
        var now = clock.GetUtcNow();
        // The clock of the plugin can be ahead
        var confirmedAt = reply.ConfirmedAt < askedAt ? reply.ConfirmedAt.Value : askedAt;
        var validFor = reply.ValidFor < TimeSpan.Zero ? TimeSpan.Zero : reply.ValidFor < MaximumValidity ? reply.ValidFor : MaximumValidity;

        try
        {
            await store.SaveAsync(question.Key, new StoredAnswer(confirmedAt, now + validFor, Pack(reply.Parts)), now, question.ReplacesNewer, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (SignInSetup.IsFromDatabase(ex))
        {
            // The answer is good. It only has to be asked again
            LogNotSaved(ex);
        }

        return new Dated<T>(reply.Content, confirmedAt);
    }

    private static byte[] Pack<TPart>(IReadOnlyList<TPart> parts)
        where TPart : IMessage<TPart>
    {
        using var result = new MemoryStream();
        using (var stream = new BrotliStream(result, CompressionLevel.Fastest, leaveOpen: true))
        {
            foreach (var part in parts)
            {
                part.WriteDelimitedTo(stream);
            }
        }

        return result.ToArray();
    }

    private static List<TPart> Unpack<TPart>(MessageParser<TPart> parser, byte[] content)
        where TPart : IMessage<TPart>
    {
        using var stream = new MemoryStream();
        using (var packed = new BrotliStream(new MemoryStream(content), CompressionMode.Decompress))
        {
            packed.CopyTo(stream);
        }

        stream.Position = 0;
        var parts = new List<TPart>();
        while (stream.Position < stream.Length)
        {
            parts.Add(parser.ParseDelimitedFrom(stream));
        }

        return parts;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The kept answers of the plugins could not be read, so the plugins are asked.")]
    private partial void LogNotRead(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "An answer of a plugin could not be kept, so it is asked again.")]
    private partial void LogNotSaved(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The kept answer to \"{Question}\" could not be used: {Reason}. The plugin is asked again.")]
    private partial void LogNotUnderstood(string question, string reason);
}
