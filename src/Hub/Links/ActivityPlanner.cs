using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Expiry;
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

    /// <summary>The newest builds and what these contain. They stay without a time, because they are delivered next. What a person marked for pruning does not.</summary>
    public static HashSet<Guid> FindKept(Snapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        // Each kind apart, because a bundle can have the name of an application
        var bundles = FindNewest([.. snapshot.Bundles.Select(x => x.Project)]);
        var kept = bundles.Concat(FindNewest([.. snapshot.Projects.Where(x => x.IsContainer)])).Concat(FindNewest([.. snapshot.Projects.Where(x => x.IsApplication && (x.LastImport != null))])).ToHashSet();
        // A cluster has one version at a time
        kept.UnionWith(snapshot.Projects.Where(x => x.IsCluster && x.IsLatest && Snapshot.HasSbom(x)).Select(x => x.Uuid));
        AddContent(snapshot, kept, bundles);
        return kept;
    }

    /// <summary>What an environment uses, with the bundles that describe it, what somebody uploaded or renewed lately, and what stays anyway.</summary>
    private static HashSet<Guid> FindNeeded(Snapshot snapshot)
    {
        var needed = FindKept(snapshot);
        needed.UnionWith(snapshot.Projects.Where(snapshot.IsInUse).Select(x => x.Uuid));
        // Also one that nobody linked, because without it nobody knows what is inside of its containers
        needed.UnionWith(snapshot.Bundles.Where(x => x.Containers.Keys.Any(c => snapshot.Usage.GetPlaces(c).Any())).Select(x => x.Project.Uuid));
        // Not the first time that Vardhall gave to each build, because nobody asked for that
        var renewed = snapshot.Projects
            .Where(x => ExpiryRecord.CanEnd(x) && !VersionLines.IsMarkedForPruning(x) && (snapshot.Expiry?.Record.Find(x) is { } time) && time.IsAskedFor && (time.EndsAt > snapshot.ReadAt))
            .Select(x => x.Uuid)
            .ToHashSet();
        needed.UnionWith(renewed);
        AddContent(snapshot, needed, renewed);
        return needed;
    }

    private static void AddContent(Snapshot snapshot, HashSet<Guid> builds, HashSet<Guid> bundles)
    {
        builds.UnionWith(snapshot.Bundles.Where(x => bundles.Contains(x.Project.Uuid)).SelectMany(x => x.Containers).SelectMany(x => snapshot.GetContainers(x.Key).Concat(x.Value.SelectMany(snapshot.Links.GetProjects))).Where(x => !VersionLines.IsMarkedForPruning(x)).Select(x => x.Uuid));
        builds.UnionWith(snapshot.Projects.Where(x => x.IsContainer && builds.Contains(x.Uuid))
            .SelectMany(x => snapshot.Links.GetApplications(x.Name, x.Version))
            .SelectMany(snapshot.Links.GetProjects)
            .Where(x => !VersionLines.IsMarkedForPruning(x))
            .Select(x => x.Uuid));
    }

    private static HashSet<Guid> FindNewest(IReadOnlyList<HubProject> projects) =>
        [.. VersionLines.FindNewest(projects), .. projects.Where(x => x.IsLatest && !VersionLines.IsMarkedForPruning(x)).Select(x => x.Uuid)];
}
