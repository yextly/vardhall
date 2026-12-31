using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Expiry;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Links;

/// <summary>Calculates what Dependency-Track has to know. An inactive build is not checked for new vulnerabilities, so what is needed becomes active. What somebody retired becomes inactive, and what nobody renewed when that is on.</summary>
internal static class ActivityPlanner
{
    /// <returns>In the order to apply them: first the builds that nobody checks at the moment, and last those that nobody checks any more.</returns>
    public static IReadOnlyList<ProjectChange> FindChanges(Snapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var active = FindNeeded(snapshot);
        active.UnionWith(snapshot.Projects.Where(x => x.IsActive && !HasEnded(snapshot, x)).Select(x => x.Uuid));
        // What somebody retired is still checked while something else has it inside
        var held = snapshot.Projects.Where(x => active.Contains(x.Uuid) && !snapshot.IsRetired(x)).Select(x => x.Uuid).ToHashSet();
        AddContent(snapshot, snapshot.Expiry?.Record, held, [.. held]);
        active.UnionWith(snapshot.Projects.Where(x => x.IsActive && held.Contains(x.Uuid) && snapshot.IsRetired(x)).Select(x => x.Uuid));
        return [.. snapshot.Projects
            .Select(x => new ProjectChange
            {
                Project = x,
                // For the version before this one, which reads them. It has none on bundles
                Tags = x.IsBundle ? new HashSet<string>() : snapshot.GetEnvironments(x).ToHashSet(StringComparer.Ordinal),
                IsActive = active.Contains(x.Uuid),
                IsRetired = snapshot.IsRetired(x),
            })
            .Where(x => (x.IsActive != x.Project.IsActive) || (x.IsRetired != VersionLines.IsMarkedForPruning(x.Project)) || !x.Tags.SetEquals(EnvironmentTags.GetNames(x.Project.Tags)))
            .OrderBy(x => x.Ends)
            .ThenBy(x => x.Project.IsActive)
            .ThenBy(x => x.Project.ToString(), StringComparer.Ordinal)];
    }

    /// <summary>The newest builds and what these contain. They stay without a time, because they are delivered next. What somebody retired does not.</summary>
    /// <param name="snapshot">The builds.</param>
    /// <param name="record">What is retired. The snapshot does not have it yet while the plan is calculated.</param>
    public static HashSet<Guid> FindKept(Snapshot snapshot, ExpiryRecord? record)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        // Each kind apart, because a bundle can have the name of an application
        var bundles = FindNewest(snapshot, record, ItemKind.Bundle, snapshot.Bundles.Select(x => x.Project));
        var kept = bundles.Concat(FindNewest(snapshot, record, ItemKind.Container, snapshot.Projects.Where(x => x.IsContainer))).Concat(FindNewest(snapshot, record, ItemKind.Application, snapshot.Projects.Where(x => x.IsApplication && (x.LastImport != null)))).ToHashSet();
        // A cluster has one version at a time
        kept.UnionWith(snapshot.Projects.Where(x => x.IsCluster && x.IsLatest && Snapshot.HasSbom(x) && !IsRetired(record, x)).Select(x => x.Uuid));
        // A VM has one SBOM, and whoever uploads it wants to have it checked. A device with a version is from before Vardhall knew VMs, and stays as it is
        kept.UnionWith(snapshot.Projects.Where(x => x.IsVm && (x.Version == null) && Snapshot.HasSbom(x) && !IsRetired(record, x)).Select(x => x.Uuid));
        AddContent(snapshot, record, kept, bundles);
        return kept;
    }

    /// <summary>What an environment uses, with the bundles that describe it, what somebody uploaded or renewed lately, and what stays anyway.</summary>
    private static HashSet<Guid> FindNeeded(Snapshot snapshot)
    {
        var needed = FindKept(snapshot, snapshot.Expiry?.Record);
        needed.UnionWith(snapshot.Projects.Where(x => ((snapshot.Expiry == null) || x.IsCluster) && snapshot.IsInUse(x)).Select(x => x.Uuid));
        // Also a bundle that nobody linked, because without it nobody knows what is inside of its containers
        needed.UnionWith(snapshot.Expiry?.Running ?? snapshot.Bundles.Where(x => x.Containers.Keys.Any(c => snapshot.Usage.GetPlaces(c).Any())).Select(x => x.Project.Uuid));
        // Not the first time that Vardhall gave to each build, because nobody asked for that
        var renewed = snapshot.Projects
            .Where(x => ExpiryRecord.CanEnd(x) && !snapshot.IsRetired(x) && (snapshot.Expiry?.Record.Find(x) is { } time) && time.IsAskedFor && (time.EndsAt > snapshot.ReadAt))
            .Select(x => x.Uuid)
            .ToHashSet();
        needed.UnionWith(renewed);
        AddContent(snapshot, snapshot.Expiry?.Record, needed, renewed);
        return needed;
    }

    private static void AddContent(Snapshot snapshot, ExpiryRecord? record, HashSet<Guid> builds, HashSet<Guid> bundles)
    {
        builds.UnionWith(snapshot.Bundles.Where(x => bundles.Contains(x.Project.Uuid)).SelectMany(x => x.Containers).SelectMany(x => snapshot.GetContainers(x.Key).Concat(x.Value.SelectMany(snapshot.Links.GetProjects))).Where(x => !StaysInactive(record, x)).Select(x => x.Uuid));
        builds.UnionWith(snapshot.Projects.Where(x => x.IsContainer && builds.Contains(x.Uuid))
            .SelectMany(x => snapshot.Links.GetApplications(x.Name, x.Version))
            .SelectMany(snapshot.Links.GetProjects)
            .Where(x => !StaysInactive(record, x))
            .Select(x => x.Uuid));
    }

    // Somebody made these inactive by hand, maybe in a bundle that is still the newest one. The update of Vardhall does not change that
    private static bool StaysInactive(ExpiryRecord? record, HubProject project) => !project.IsActive && (record?.IsRetiredByTag(project) ?? VersionLines.IsMarkedForPruning(project));

    private static bool IsRetired(ExpiryRecord? record, HubProject project) => record?.IsRetired(project) ?? VersionLines.IsMarkedForPruning(project);

    private static bool HasEnded(Snapshot snapshot, HubProject project) =>
        (snapshot.IsRetired(project) && (snapshot.Expiry?.IsWaitingToEnd(project) != true))
        || (snapshot.Expiry is { Record.IsOn: true } plan && ((plan.Find(project)?.State == EndState.Over) || (project.IsCluster && HasNewerCluster(snapshot, project)) || (project.IsVm && HasNewerVm(snapshot, project))));

    // It has one version at a time
    private static bool HasNewerCluster(Snapshot snapshot, HubProject cluster) =>
        !cluster.IsLatest && snapshot.Projects.Any(x => x.IsCluster && x.IsLatest && Snapshot.HasSbom(x) && (x.Name == cluster.Name));

    // Without an SBOM of the VM, nothing else is checked instead of the old devices
    private static bool HasNewerVm(Snapshot snapshot, HubProject vm) =>
        (vm.Version != null) && snapshot.GetVersions(vm).Any(x => (x.Version == null) && Snapshot.HasSbom(x));

    private static HashSet<Guid> FindNewest(Snapshot snapshot, ExpiryRecord? record, ItemKind kind, IEnumerable<HubProject> projects)
    {
        List<HubProject> all = [.. projects, .. record?.GetDeleted(kind, snapshot.Projects) ?? []];
        return [.. VersionLines.FindNewest(all, x => IsRetired(record, x)), .. all.Where(x => x.IsLatest && !IsRetired(record, x)).Select(x => x.Uuid)];
    }
}
