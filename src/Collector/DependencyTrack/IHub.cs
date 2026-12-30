using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Uploads;

namespace Yextly.Vardhall.Collector.DependencyTrack;

internal interface IHub
{
    Task<IReadOnlyList<HubProject>> GetProjectsAsync(CancellationToken cancellationToken);

    /// <summary>Reads the content of each bundle in the list. The other projects are left out.</summary>
    Task<IReadOnlyList<Bundle>> GetBundlesAsync(IReadOnlyList<HubProject> projects, CancellationToken cancellationToken);

    /// <summary>Changes the tags that <paramref name="ownsTag"/> accepts, and the state. All the rest stays as it is.</summary>
    Task UpdateAsync(Guid project, IReadOnlySet<string> tags, Func<string, bool> ownsTag, bool isActive, bool? isRetired, CancellationToken cancellationToken);

    /// <summary>Sends an SBOM, and creates its entry when there is none. The import goes on after the answer.</summary>
    /// <returns>The token to ask for the state of the import.</returns>
    Task<Guid> UploadAsync(SbomUpload upload, CancellationToken cancellationToken);

    Task<ImportState> GetImportStateAsync(Guid token, CancellationToken cancellationToken);
}
