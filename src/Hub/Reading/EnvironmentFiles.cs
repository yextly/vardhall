using System.Collections.Immutable;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Storage;

namespace Yextly.Vardhall.Hub.Reading;

/// <param name="Timestamp">The time that the last trusted file has.</param>
/// <param name="DataFrom">From when everything is that the hub shows for the environment. Null when that is not known.</param>
/// <param name="SavedAt">When that was kept.</param>
internal sealed record FileAge(DateTimeOffset Timestamp, DateTimeOffset? DataFrom, DateTimeOffset SavedAt);

/// <summary>Remembers how old the data of each environment are. When nobody runs "vardhall mark" any more, everything else looks as before.</summary>
internal interface IEnvironmentFiles
{
    /// <returns>By name, whatever its case is. One is missing when no file came since Vardhall keeps this.</returns>
    Task<IReadOnlyDictionary<string, FileAge>> GetAsync(CancellationToken cancellationToken);

    /// <summary>For environments that a person confirmed as gone.</summary>
    Task ForgetAsync(IReadOnlyList<string> gone, CancellationToken cancellationToken);

    /// <summary>Only after everything that the files say is in the hub.</summary>
    Task SaveAsync(IReadOnlyDictionary<string, TrustedFile> files, CancellationToken cancellationToken);
}

/// <summary>For a test installation, which has no database.</summary>
internal sealed class MemoryEnvironmentFiles(TimeProvider clock) : IEnvironmentFiles
{
    private ImmutableDictionary<string, FileAge> _files = ImmutableDictionary.Create<string, FileAge>(StringComparer.OrdinalIgnoreCase);

    public Task<IReadOnlyDictionary<string, FileAge>> GetAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyDictionary<string, FileAge>>(_files);

    public Task ForgetAsync(IReadOnlyList<string> gone, CancellationToken cancellationToken)
    {
        ImmutableInterlocked.Update(ref _files, x => x.RemoveRange(gone.Select(DatabaseRunningContainers.Clean)));
        return Task.CompletedTask;
    }

    public Task SaveAsync(IReadOnlyDictionary<string, TrustedFile> files, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        ImmutableInterlocked.Update(ref _files, known => files.Aggregate(known, (x, file) =>
        {
            var name = DatabaseRunningContainers.Clean(file.Key);
            var old = x.GetValueOrDefault(name);
            return old?.Timestamp > file.Value.Timestamp ? x
                : x.SetItem(name, file.Value.DataFrom == null ? new FileAge(file.Value.Timestamp, old?.DataFrom, old?.SavedAt ?? now) : new FileAge(file.Value.Timestamp, file.Value.DataFrom, now));
        }));
        return Task.CompletedTask;
    }
}

internal sealed class DatabaseEnvironmentFiles(IServiceScopeFactory scopes, TimeProvider clock) : IEnvironmentFiles
{
    public async Task<IReadOnlyDictionary<string, FileAge>> GetAsync(CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var files = await scope.ServiceProvider.GetRequiredService<VardhallDbContext>().EnvironmentFiles.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
            // Two names can be the same here and not in the database, such as with the two small sigmas. The older data are the careful answer
            return files
                .GroupBy(x => x.Environment, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.OrderBy(f => f.DataFrom != null).ThenBy(f => f.DataFrom).First())
                .ToDictionary(x => x.Environment, x => new FileAge(x.Timestamp, x.DataFrom, x.SavedAt), StringComparer.OrdinalIgnoreCase);
        }
    }

    public async Task ForgetAsync(IReadOnlyList<string> gone, CancellationToken cancellationToken)
    {
        if (gone.Count == 0)
        {
            return;
        }

        List<string> names = [.. gone.Select(DatabaseRunningContainers.Clean)];
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            await scope.ServiceProvider.GetRequiredService<VardhallDbContext>().EnvironmentFiles.Where(x => names.Contains(x.Environment)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task SaveAsync(IReadOnlyDictionary<string, TrustedFile> files, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var database = scope.ServiceProvider.GetRequiredService<VardhallDbContext>();
            var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                // Another copy of Vardhall can do the same at this moment
                await database.LockRunningContainersAsync(cancellationToken).ConfigureAwait(false);
                var known = await database.EnvironmentFiles.ToDictionaryAsync(x => x.Environment, StringComparer.Ordinal, cancellationToken).ConfigureAwait(false);
                // Two strange names can become the same one
                foreach (var file in files.GroupBy(x => DatabaseRunningContainers.Clean(x.Key), x => x.Value, StringComparer.Ordinal).Select(x => (Name: x.Key, Value: x.MinBy(f => f.Timestamp)!)))
                {
                    // The database takes only times in UTC
                    var (timestamp, from) = (file.Value.Timestamp.ToUniversalTime(), file.Value.DataFrom?.ToUniversalTime());
                    if (!known.TryGetValue(file.Name, out var row))
                    {
                        database.EnvironmentFiles.Add(new EnvironmentFile { Environment = file.Name, Timestamp = timestamp, DataFrom = from, SavedAt = now });
                    }
                    else if (timestamp >= row.Timestamp)
                    {
                        (row.Timestamp, row.DataFrom, row.SavedAt) = (timestamp, from ?? row.DataFrom, from == null ? row.SavedAt : now);
                    }
                }

                await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
