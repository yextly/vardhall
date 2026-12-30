using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Reading;

namespace Yextly.Vardhall.Hub.Views;

/// <summary>The builds and environments that contain a vulnerability. Complete, or a failure.</summary>
internal static class AffectedView
{
    public static async Task<AffectedResult> CreateAsync(HubReader reader, string number, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);

        var (names, ids, notAsked) = await reader.FindVulnerabilityEverywhereAsync(number, cancellationToken).ConfigureAwait(false);
        if (ids.Count == 0)
        {
            return new AffectedResult { Names = names, Builds = [], ObsoleteBuilds = [], NotAsked = notAsked };
        }

        var snapshot = await reader.ReadCurrentBuildsAsync(cancellationToken).ConfigureAwait(false);
        List<HubProject> builds = [.. ids.Select(snapshot.Find).OfType<HubProject>().OrderBy(x => x.ToString(), StringComparer.Ordinal)];

        return builds.Count == ids.Count
            ? new AffectedResult
            {
                Names = names,
                Builds = [.. builds.Where(x => x.IsActive).Select(x => Create(snapshot, x))],
                ObsoleteBuilds = [.. builds.Where(x => !x.IsActive).Select(x => x.ToString())],
                NotAsked = notAsked,
            }
            : throw new PluginFailureException("The builds changed during the search. Try again.", canPassByItself: true);
    }

    private static AffectedBuild Create(Snapshot snapshot, HubProject project)
    {
        List<HubProject> bundles = project.IsApplication ? [.. snapshot.GetBundles(project)] : [];

        return new AffectedBuild
        {
            Build = project.ToString(),
            IsContainer = project.IsContainer,
            IsCluster = project.IsCluster,
            IsVm = project.IsVm,
            Environments = snapshot.GetEnvironments(project),
            IsShipped = project.IsApplication && snapshot.Links.IsShipped(project),
            Bundles = [.. bundles.Where(x => x.IsActive).Select(x => x.ToString()).Order(StringComparer.Ordinal)],
        };
    }
}
