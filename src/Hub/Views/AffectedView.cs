using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Reading;

namespace Yextly.Vardhall.Hub.Views;

/// <summary>The builds and environments that contain a vulnerability. Complete, or a failure.</summary>
internal static class AffectedView
{
    public static async Task<AffectedResult> CreateAsync(HubReader reader, TimeProvider clock, string number, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(clock);

        var (names, ids, notAsked) = await reader.FindVulnerabilityEverywhereAsync(number, cancellationToken).ConfigureAwait(false);
        if (ids.Count == 0)
        {
            return new AffectedResult { Names = names, Builds = [], ObsoleteBuilds = [], NotAsked = notAsked };
        }

        var source = await reader.GetInventoryAsync(cancellationToken).ConfigureAwait(false);
        var inventory = await source.Container.ReadCurrentBuildsAsync(source.Plugin, cancellationToken).ConfigureAwait(false);
        var snapshot = new Snapshot(clock.GetUtcNow(), inventory, [], isComplete: false, [], []);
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
            Environments = snapshot.GetEnvironments(project),
            IsInBundle = bundles.Count > 0,
            Bundles = [.. bundles.Where(x => x.IsActive).Select(x => x.ToString()).Order(StringComparer.Ordinal)],
        };
    }
}
