using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Uploads;

namespace Yextly.Vardhall.Web.Reading;

/// <summary>Answers from a reading that is already there, so a search does not read all the bundles again.</summary>
internal sealed class SnapshotHub(Snapshot snapshot) : IHub
{
    public Task<IReadOnlyList<HubProject>> GetProjectsAsync(CancellationToken cancellationToken) => Task.FromResult(snapshot.Projects);

    public Task<IReadOnlyList<Bundle>> GetBundlesAsync(IReadOnlyList<HubProject> projects, CancellationToken cancellationToken) => Task.FromResult(snapshot.Bundles);

    public Task UpdateAsync(Guid project, IReadOnlySet<string> tags, Func<string, bool> ownsTag, bool isActive, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<Guid> UploadAsync(SbomUpload upload, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ImportState> GetImportStateAsync(Guid token, CancellationToken cancellationToken) => throw new NotSupportedException();
}
