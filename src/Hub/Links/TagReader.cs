using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.SignIn;

namespace Yextly.Vardhall.Hub.Links;

/// <summary>Reads what an earlier version wrote about the environments: the tags of the builds, and what ran without an SBOM. A build is in use in the same environments as before.</summary>
internal static class TagReader
{
    /// <param name="projects">Everything in the hub, inactive builds included.</param>
    /// <param name="links">What is inside of the bundles and containers.</param>
    /// <param name="running">The containers without an SBOM.</param>
    /// <param name="times">From when the data of the environments are.</param>
    /// <param name="duration">For how long each link counts.</param>
    /// <param name="now">The current time.</param>
    public static IReadOnlyList<Place> Read(IReadOnlyList<HubProject> projects, BundleLinks links, IReadOnlyList<UncheckedContainer> running, IReadOnlyDictionary<string, FileAge> times, TimeSpan duration, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(running);
        ArgumentNullException.ThrowIfNull(times);

        // After a failed upload the hub does not know what an entry is
        var listed = links.Bundles.SelectMany(x => x.Containers.Keys).Concat(running.Select(x => x.Container)).Select(x => BundleLinks.GetKey(x.Name, x.Version)).ToHashSet();
        bool IsContainer(HubProject project) => project.IsContainer || (project.IsEmpty && listed.Contains(BundleLinks.GetKey(project.Name, project.Version)));

        var clusters = projects.Where(x => x.IsCluster).ToList();
        var clusterNames = clusters.Select(x => EnvironmentTags.Normalize(x.Name)).ToHashSet(StringComparer.Ordinal);
        var clustersOf = Group(clusters, x => x);
        var containersOf = Group(projects.Where(IsContainer), x => new LinkTarget(ItemKind.Container, x.Name, x.Version))
            .SelectMany(x => x.Select(t => (x.Key, Target: t)))
            .Concat(running.Select(x => (Key: EnvironmentTags.Normalize(x.Environment), Target: LinkTarget.Create(x.Container))))
            .ToLookup(x => x.Key, x => x.Target, StringComparer.Ordinal);
        var applicationsOf = Group(projects.Where(x => x.IsApplication && !IsContainer(x)), x => new LinkTarget(ItemKind.Application, x.Name, x.Version));

        return [.. clustersOf.Select(x => x.Key).Concat(containersOf.Select(x => x.Key)).Concat(applicationsOf.Select(x => x.Key))
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(CreatePlace)];

        Place CreatePlace(string name)
        {
            var isCluster = clusterNames.Contains(name);
            var cluster = isCluster ? null : clustersOf[name].OrderByDescending(x => x.IsLatest).ThenByDescending(x => x.LastImport).FirstOrDefault();
            // The builds that a cluster shares had the tag of each environment on it
            var shared = cluster == null ? "" : EnvironmentTags.Normalize(cluster.Name);
            var sharedKeys = containersOf[shared].Concat(applicationsOf[shared]).Select(x => x.Key).ToHashSet();
            var inside = containersOf[name].SelectMany(x => links.GetApplications(x.Name, x.Version)).Select(x => BundleLinks.GetKey(x.Name, x.Version)).ToHashSet();

            IEnumerable<LinkTarget> targets =
            [
                .. cluster == null ? Enumerable.Empty<LinkTarget>() : [new LinkTarget(ItemKind.Cluster, cluster.Name, null)],
                .. containersOf[name].Where(x => !sharedKeys.Contains(x.Key)),
                .. applicationsOf[name].Where(x => !sharedKeys.Contains(x.Key) && !inside.Contains(x.Key.Key)),
            ];
            var file = times.GetValueOrDefault(DatabaseEarlierEnvironments.Clean(name));

            return new Place
            {
                Kind = isCluster ? ItemKind.Cluster : ItemKind.Environment,
                Name = name,
                IsKindKnown = isCluster,
                LastFile = file?.Timestamp,
                Links = [.. targets.DistinctBy(x => x.Key).Select(x => new PlaceLink { Target = x, DataFrom = file?.DataFrom, RenewedAt = now, RenewedBy = AuditLog.System, EndsAt = now + duration })],
            };
        }
    }

    private static ILookup<string, T> Group<T>(IEnumerable<HubProject> projects, Func<HubProject, T> select) =>
        projects.SelectMany(x => EnvironmentTags.GetNames(x.Tags).Select(t => (Name: t, Item: select(x)))).ToLookup(x => x.Name, x => x.Item, StringComparer.Ordinal);
}
