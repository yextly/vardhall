using System.Collections.Immutable;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Storage;

namespace Yextly.Vardhall.Hub.Reading;

/// <summary>Remembers what the last "vardhall mark" found in each environment without an SBOM in the hub.</summary>
internal interface IRunningContainers
{
    Task<IReadOnlyList<UncheckedContainer>> GetAsync(CancellationToken cancellationToken);

    /// <param name="found">What runs there now.</param>
    /// <param name="replaced">The environments whose earlier containers are forgotten.</param>
    /// <param name="cancellationToken">Stops it before anything changed.</param>
    Task SaveAsync(IReadOnlyList<UncheckedContainer> found, IReadOnlyList<string> replaced, CancellationToken cancellationToken);
}

/// <summary>For a test installation, which has no database.</summary>
internal sealed class MemoryRunningContainers : IRunningContainers
{
    private ImmutableHashSet<UncheckedContainer> _containers = [];

    public Task<IReadOnlyList<UncheckedContainer>> GetAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<UncheckedContainer>>([.. _containers]);

    public Task SaveAsync(IReadOnlyList<UncheckedContainer> found, IReadOnlyList<string> replaced, CancellationToken cancellationToken)
    {
        ImmutableInterlocked.Update(ref _containers, x => x.Where(c => !replaced.Contains(c.Environment)).Concat(found).ToImmutableHashSet());
        return Task.CompletedTask;
    }
}

internal sealed class DatabaseRunningContainers(IServiceScopeFactory scopes) : IRunningContainers
{
    public async Task<IReadOnlyList<UncheckedContainer>> GetAsync(CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            return await scope.ServiceProvider.GetRequiredService<VardhallDbContext>().RunningContainers
                .Select(x => new UncheckedContainer(x.Environment, new ContainerReference { Name = x.Name, Version = x.Version }))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
        }
    }

    public async Task SaveAsync(IReadOnlyList<UncheckedContainer> found, IReadOnlyList<string> replaced, CancellationToken cancellationToken)
    {
        List<string> environments = [.. replaced.Select(Clean)];
        var containers = found.Select(x => new UncheckedContainer(Clean(x.Environment), new ContainerReference { Name = Clean(x.Container.Name), Version = Clean(x.Container.Version) }));

        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var database = scope.ServiceProvider.GetRequiredService<VardhallDbContext>();
            var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                // Another copy of Vardhall can do the same at this moment
                await database.LockRunningContainersAsync(cancellationToken).ConfigureAwait(false);
                await database.RunningContainers.Where(x => environments.Contains(x.Environment)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
                var known = await database.RunningContainers.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
                database.RunningContainers.AddRange(containers
                    .Except(known.Select(x => new UncheckedContainer(x.Environment, new ContainerReference { Name = x.Name, Version = x.Version })))
                    .Select(x => new RunningContainer { Id = Guid.NewGuid(), Environment = x.Environment, Name = x.Container.Name, Version = x.Container.Version }));
                await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    // PostgreSQL does not take every character, and a strange name must not stop the marking of all the others
    private static string Clean(string name) => string.Concat(name.Select(x => char.IsControl(x) || char.IsSurrogate(x) ? '?' : x));
}
