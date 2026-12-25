namespace Yextly.Vardhall.Collector.Hub;

internal interface IHub
{
    Task<IReadOnlyList<HubProject>> GetProjectsAsync(CancellationToken cancellationToken);

    /// <summary>Changes the tags that <paramref name="ownsTag"/> accepts, and the state. All the rest stays as it is.</summary>
    Task UpdateAsync(Guid project, IReadOnlySet<string> tags, Func<string, bool> ownsTag, bool isActive, CancellationToken cancellationToken);
}
