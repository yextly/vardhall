using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Reading;

namespace Yextly.Vardhall.Hub.Links;

/// <summary>Calculates what Dependency-Track has to know. An inactive build is not checked for new vulnerabilities, so what is needed becomes active, and nothing becomes inactive.</summary>
internal static class ActivityPlanner
{
    /// <returns>In the order to apply them: first the builds that nobody checks at the moment.</returns>
    public static IReadOnlyList<ProjectChange> FindChanges(Snapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var needed = FindNeeded(snapshot);
        return [.. snapshot.Projects
            .Select(x => new ProjectChange
            {
                Project = x,
                // For the version before this one, which reads them. It has none on bundles
                Tags = x.IsBundle ? new HashSet<string>() : snapshot.GetEnvironments(x).ToHashSet(StringComparer.Ordinal),
                IsActive = x.IsActive || needed.Contains(x.Uuid),
            })
            .Where(x => (x.IsActive != x.Project.IsActive) || !x.Tags.SetEquals(EnvironmentTags.GetNames(x.Project.Tags)))
            .OrderBy(x => x.Project.IsActive)
            .ThenBy(x => x.Project.ToString(), StringComparer.Ordinal)];
    }

    /// <summary>What an environment uses, with the bundles that describe it, the newest builds, and what these contain.</summary>
    private static HashSet<Guid> FindNeeded(Snapshot snapshot)
    {
        var bundles = snapshot.Bundles.Select(x => x.Project).ToList();
        // Each kind apart, because a bundle can have the name of an application
        var newestBundles = FindNewest(bundles);
        var newest = newestBundles.Concat(FindNewest([.. snapshot.Projects.Where(x => x.IsContainer)])).Concat(FindNewest(snapshot.Links.Applications)).ToHashSet();
        // A cluster has one version at a time
        var needed = snapshot.Projects.Where(x => snapshot.IsInUse(x) || newest.Contains(x.Uuid) || (x.IsCluster && x.IsLatest && Snapshot.HasSbom(x))).Select(x => x.Uuid).ToHashSet();
        // Also one that nobody linked, because without it nobody knows what is inside of its containers
        needed.UnionWith(snapshot.Bundles.Where(x => x.Containers.Keys.Any(c => snapshot.Usage.GetPlaces(c).Any())).Select(x => x.Project.Uuid));

        // What the newest bundle delivers stays checked too, because it is delivered next. What a person marked for pruning does not
        var containers = snapshot.Bundles.Where(x => newestBundles.Contains(x.Project.Uuid)).SelectMany(x => x.Containers.Keys).SelectMany(snapshot.GetContainers).Where(x => !VersionLines.IsMarkedForPruning(x));
        needed.UnionWith(containers.Select(x => x.Uuid));
        var applications = snapshot.Projects.Where(x => x.IsContainer && needed.Contains(x.Uuid))
            .SelectMany(x => snapshot.Links.GetApplications(x.Name, x.Version))
            .SelectMany(snapshot.Links.GetProjects)
            .Where(x => !VersionLines.IsMarkedForPruning(x));
        needed.UnionWith(applications.Select(x => x.Uuid));
        return needed;
    }

    private static HashSet<Guid> FindNewest(IReadOnlyList<HubProject> projects) =>
        [.. VersionLines.FindNewest(projects), .. projects.Where(x => x.IsLatest && !VersionLines.IsMarkedForPruning(x)).Select(x => x.Uuid)];
}
