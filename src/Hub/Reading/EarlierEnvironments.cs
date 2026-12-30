using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Storage;

namespace Yextly.Vardhall.Hub.Reading;

/// <param name="DataFrom">From when everything was that the hub showed for the environment. Null when that was not known.</param>
/// <param name="Timestamp">The time that the last trusted file had.</param>
/// <param name="SavedAt">When that was kept.</param>
internal sealed record FileAge(DateTimeOffset Timestamp, DateTimeOffset? DataFrom, DateTimeOffset SavedAt);

/// <summary>What the version before this one kept about the environments, next to the tags of the builds. It is read only until it was taken over. Without a database there is none.</summary>
internal interface IEarlierEnvironments
{
    Task<(IReadOnlyList<UncheckedContainer> Running, IReadOnlyDictionary<string, FileAge> Files)> GetAsync(CancellationToken cancellationToken);
}

internal sealed class NoEarlierEnvironments : IEarlierEnvironments
{
    public Task<(IReadOnlyList<UncheckedContainer> Running, IReadOnlyDictionary<string, FileAge> Files)> GetAsync(CancellationToken cancellationToken) =>
        Task.FromResult<(IReadOnlyList<UncheckedContainer>, IReadOnlyDictionary<string, FileAge>)>(([], new Dictionary<string, FileAge>()));
}

internal sealed class DatabaseEarlierEnvironments(IServiceScopeFactory scopes) : IEarlierEnvironments
{
    public async Task<(IReadOnlyList<UncheckedContainer> Running, IReadOnlyDictionary<string, FileAge> Files)> GetAsync(CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var database = scope.ServiceProvider.GetRequiredService<VardhallDbContext>();
            var running = await database.RunningContainers
                .Select(x => new UncheckedContainer(x.Environment, new ContainerReference { Name = x.Name, Version = x.Version }))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            var files = await database.EnvironmentFiles.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
            // Two names can be the same here and not in the database, such as with the two small sigmas. The older data are the careful answer
            return (running, files
                .GroupBy(x => x.Environment, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.OrderBy(f => f.DataFrom != null).ThenBy(f => f.DataFrom).First())
                .ToDictionary(x => x.Environment, x => new FileAge(x.Timestamp, x.DataFrom, x.SavedAt), StringComparer.OrdinalIgnoreCase));
        }
    }

    /// <summary>How that version wrote a name, because PostgreSQL does not take every character.</summary>
    public static string Clean(string name) => string.Concat(name.Select(x => char.IsControl(x) || char.IsSurrogate(x) ? '?' : x));
}
