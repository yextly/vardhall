using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Views;

internal static class EnvironmentView
{
    public static IReadOnlyList<EnvironmentSummary> GetList(Snapshot snapshot)
    {
        var missing = MissingBuilds.Find(snapshot);
        var worst = (snapshot.Expiry?.Links ?? []).GroupBy(x => x.Place.Name, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.Max(l => l.State), StringComparer.Ordinal);

        return [.. snapshot.ShownEnvironments.Select(name =>
        {
            var builds = GetBuilds(snapshot, name);
            var (notChecked, notIdentified) = CountUnchecked(snapshot, builds);

            return new EnvironmentSummary
            {
                Name = name,
                Applications = snapshot.CreateLinks(builds.Where(x => x.IsApplication)),
                Containers = builds.Count(x => x.IsContainer),
                Vms = VmView.Count(snapshot, name),
                IsVm = snapshot.Usage.IsVm(name),
                Findings = CountFindings(snapshot, builds, name),
                Missing = missing.Count(x => x.Environments.Contains(name, StringComparer.Ordinal)),
                UncheckedComponents = notChecked + notIdentified,
                Age = GetAge(snapshot, name),
                Reports = worst.GetValueOrDefault(name),
            };
        })];
    }

    /// <returns>Null when nothing is known to run there.</returns>
    public static EnvironmentDetail? GetDetail(Snapshot snapshot, string name)
    {
        if (snapshot.Environments.FirstOrDefault(x => x == EnvironmentTags.Normalize(name)) is not { } known)
        {
            return null;
        }

        var builds = GetBuilds(snapshot, known);
        var (notChecked, notIdentified) = CountUnchecked(snapshot, builds);

        return new EnvironmentDetail
        {
            Name = known,
            Applications = CreateBuilds(snapshot, builds.Where(x => x.IsApplication), known),
            Containers = CreateBuilds(snapshot, builds.Where(x => x.IsContainer), known),
            Clusters = CreateBuilds(snapshot, builds.Where(x => x.IsCluster), known),
            Vms = VmView.GetList(snapshot, report: null, known),
            Findings = CountFindings(snapshot, builds, known),
            Missing = [.. MissingBuilds.Find(snapshot).Where(x => x.Environments.Contains(known, StringComparer.Ordinal)).Select(x => MissingBuilds.Show(snapshot, x))],
            Bundles = [.. snapshot.Bundles
                .Select(x => (Bundle: x, IsLinked: snapshot.IsUsedIn(x.Project, known)))
                .Where(x => x.Bundle.Project.IsActive || x.IsLinked)
                .Select(x => new BundleMatch(snapshot.CreateLink(x.Bundle.Project), x.Bundle.Containers.Keys.Count(c => snapshot.Usage.GetPlaces(c).Contains(known, StringComparer.Ordinal)), x.Bundle.Containers.Count, x.IsLinked))
                .Where(x => (x.Used > 0) || x.IsLinked)
                .OrderByDescending(x => x.IsLinked)
                .ThenByDescending(x => (double)x.Used / Math.Max(x.Total, 1))
                .ThenBy(x => x.Bundle.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Bundle.Version, StringComparer.OrdinalIgnoreCase)],
            NotCheckedComponents = notChecked,
            NotIdentifiedComponents = notIdentified,
            Age = GetAge(snapshot, known),
            Reports = ExpiryView.GetReports(snapshot, known),
            OldClusters = GetOldClusters(snapshot, known),
            VmsWithOldReports = GetVmsWithOldReports(snapshot, known),
        };
    }

    public static DataAge GetAge(Snapshot snapshot, string name) => new(snapshot.GetDataTime(name));

    // What it shares runs in the environment too, and is reported apart
    private static List<string> GetOldClusters(Snapshot snapshot, string name)
    {
        var clusters = snapshot.Usage.Places.Where(x => x.Name == name).SelectMany(x => x.Links).Where(x => x.Target.Kind == ItemKind.Cluster).Select(x => EnvironmentTags.Normalize(x.Target.Name)).ToHashSet(StringComparer.Ordinal);
        return [.. (snapshot.Expiry?.Links ?? []).Where(x => (x.State == EndState.Over) && (x.Place.Kind == ItemKind.Cluster) && clusters.Contains(x.Place.Name)).Select(x => x.Place.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    private static List<string> GetVmsWithOldReports(Snapshot snapshot, string name)
    {
        var vms = snapshot.Usage.GetVms(name).ToHashSet(StringComparer.Ordinal);
        return [.. (snapshot.Expiry?.Links ?? []).Where(x => (x.State == EndState.Over) && (x.Place.Kind == ItemKind.Vm) && vms.Contains(x.Place.Name)).Select(x => x.Place.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    private static List<HubProject> GetBuilds(Snapshot snapshot, string name) => [.. snapshot.Projects.Where(x => !x.IsBundle && snapshot.IsUsedIn(x, name))];

    // None is not zero when no build that the hub knows there has an SBOM
    private static (int? NotChecked, int? NotIdentified) CountUnchecked(Snapshot snapshot, List<HubProject> builds) => builds.Exists(Snapshot.HasSbom) ? snapshot.CountUnchecked(builds) : (null, null);

    // One build that is not known makes the whole number unknown
    private static int? CountFindings(Snapshot snapshot, IEnumerable<HubProject> builds, string name)
    {
        var findings = builds.Select(x => snapshot.GetFindings(x, name)).ToList();
        return (findings.Count == 0) || findings.Contains(null) ? null : findings.SelectMany(x => x!).DistinctBy(FindingKey.Create).Count();
    }

    public static IReadOnlyList<EnvironmentBuild> CreateBuilds(Snapshot snapshot, IEnumerable<HubProject> builds, string name) =>
        [.. builds
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Version, StringComparer.OrdinalIgnoreCase)
            .Select(x => new EnvironmentBuild
            {
                Build = snapshot.CreateLink(x),
                Newest = snapshot.GetNewest(x) is { } newest ? snapshot.CreateLink(newest) : null,
                Findings = snapshot.GetFindings(x, name)?.DistinctBy(FindingKey.Create).Count(),
                Worst = snapshot.GetFindings(x, name)?.Select(f => f.Vulnerability.GetRating()).MaxBy(r => (r.Severity, r.Score ?? 0)),
            })];
}
