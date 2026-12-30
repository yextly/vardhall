using System.Collections.Immutable;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Storage;

namespace Yextly.Vardhall.Hub.Reading;

/// <summary>Remembers which applications are inside each container, when its upload said it.</summary>
internal interface IContainerContents
{
    Task<IReadOnlyList<ContainerContent>> GetAsync(CancellationToken cancellationToken);

    /// <summary>Replaces what an earlier upload said about the same container.</summary>
    Task SaveAsync(ContainerContent content, CancellationToken cancellationToken);
}

/// <summary>For a test installation, which has no database.</summary>
internal sealed class MemoryContainerContents : IContainerContents
{
    private ImmutableDictionary<ContainerReference, ContainerContent> _contents = ImmutableDictionary<ContainerReference, ContainerContent>.Empty;

    public Task<IReadOnlyList<ContainerContent>> GetAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ContainerContent>>([.. _contents.Values]);

    public Task SaveAsync(ContainerContent content, CancellationToken cancellationToken)
    {
        ImmutableInterlocked.Update(ref _contents, x => x.SetItem(content.Container, content));
        return Task.CompletedTask;
    }
}

internal sealed class DatabaseContainerContents(IServiceScopeFactory scopes) : IContainerContents
{
    public async Task<IReadOnlyList<ContainerContent>> GetAsync(CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var rows = await scope.ServiceProvider.GetRequiredService<VardhallDbContext>().ContainerApplications.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
            return [.. rows
                .GroupBy(x => new ContainerReference { Name = x.Container, Version = x.Tag }, x => new ApplicationReference { Name = x.Name, Version = x.Version })
                .Select(x => new ContainerContent(x.Key, x.ToHashSet()))];
        }
    }

    public async Task SaveAsync(ContainerContent content, CancellationToken cancellationToken)
    {
        var (name, tag) = (content.Container.Name, content.Container.Version);
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var database = scope.ServiceProvider.GetRequiredService<VardhallDbContext>();
            var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                // Two uploads of the same container at this moment would otherwise leave the applications of both
                await database.LockContainerApplicationsAsync(cancellationToken).ConfigureAwait(false);
                await database.ContainerApplications.Where(x => (x.Container == name) && (x.Tag == tag)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
                database.ContainerApplications.AddRange(content.Applications.Select(x => new ContainerApplication { Id = Guid.NewGuid(), Container = name, Tag = tag, Name = x.Name, Version = x.Version }));
                await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
