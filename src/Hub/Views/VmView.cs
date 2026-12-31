using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Views;

/// <summary>The servers, also those that somebody linked and nobody checked.</summary>
internal static class VmView
{
    /// <param name="snapshot">The reading.</param>
    /// <param name="report">Knows the operating systems. Null when nobody waited for it.</param>
    /// <param name="environment">Only those there, with what is open there. Null for all of them.</param>
    public static IReadOnlyList<VmSummary> GetList(Snapshot snapshot, SupportReport? report, string? environment = null)
    {
        var known = Find(snapshot, environment).Select(x => new VmSummary
        {
            Build = snapshot.CreateLink(x),
            Environments = snapshot.GetShownEnvironments(x),
            System = report?.Builds.GetValueOrDefault(x.Uuid) is { } matches ? CreateSystem(matches, report.Today, report.SoonDays) : null,
            Urgent = FindingViews.CountUrgent(snapshot, environment == null ? snapshot.GetFindings(x) : snapshot.GetFindings(x, environment)),
            SbomFrom = snapshot.GetSbomTime(x),
            IsOld = snapshot.IsSbomOld(x),
            RunsSomething = RunsSomething(snapshot, x.Name),
        });
        var missing = FindMissing(snapshot, environment).Select(x => new VmSummary
        {
            Build = snapshot.CreateLink(x.First().Target),
            Environments = [.. snapshot.LeaveOutVms(x.Select(u => u.Environment)).Where(e => (e != x.Key) || !snapshot.Usage.IsVm(e)).Order(StringComparer.OrdinalIgnoreCase)],
            RunsSomething = RunsSomething(snapshot, x.Key),
        });
        return [.. known.Concat(missing).OrderBy(x => x.Build.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Without those that ended, which only the list still shows.</summary>
    public static int Count(Snapshot snapshot, string? environment = null) =>
        Find(snapshot, environment).Count(x => x.IsActive || snapshot.IsInUse(x)) + FindMissing(snapshot, environment).Count();

    /// <summary>The ones that somebody linked, and whose SBOM is old.</summary>
    public static IReadOnlyList<string> FindOld(Snapshot snapshot) =>
        [.. Find(snapshot, null).Where(x => snapshot.IsInUse(x) && snapshot.IsSbomOld(x)).Select(x => x.Name).Order(StringComparer.OrdinalIgnoreCase)];

    public static VmDetail CreateDetail(Snapshot snapshot, HubProject vm, BuildMatches matches, DateOnly today, int soonDays)
    {
        ArgumentNullException.ThrowIfNull(vm);

        var name = EnvironmentTags.Normalize(vm.Name);
        var place = snapshot.Usage.Places.FirstOrDefault(x => (x.Kind == ItemKind.Vm) && (x.Name == name));
        List<HubProject> builds = place == null ? [] : [.. snapshot.Usage.FollowOwn(place).Builds.Select(snapshot.Find).OfType<HubProject>().Where(x => !x.IsVm)];
        var upload = snapshot.FindUpload(vm);

        return new VmDetail
        {
            System = CreateSystem(matches, today, soonDays),
            SbomFrom = snapshot.GetSbomTime(vm),
            IsOld = snapshot.IsSbomOld(vm),
            ComponentsBefore = upload is { ShortUploads: > 0 } ? upload.UsualComponents : null,
            Components = upload?.Components ?? 0,
            Applications = EnvironmentView.CreateBuilds(snapshot, builds.Where(x => x.IsApplication), name),
            Containers = EnvironmentView.CreateBuilds(snapshot, builds.Where(x => x.IsContainer), name),
            Bundles = snapshot.CreateLinks(builds.Where(x => x.IsBundle)),
            Missing = place == null ? [] : [.. MissingBuilds.Find(snapshot).Where(x => (x.Build.Kind != BuildKind.Vm) && x.Environments.Contains(name, StringComparer.Ordinal)).Select(x => MissingBuilds.Show(snapshot, x))],
            Reports = ExpiryView.GetReports(snapshot, name, ItemKind.Vm),
        };
    }

    // One old device can be linked while the VM has a newer SBOM
    private static IEnumerable<HubProject> Find(Snapshot snapshot, string? environment) =>
        snapshot.Projects.Where(x => x.IsVm && Snapshot.HasSbom(x) && (environment == null ? snapshot.IsNewest(x) || snapshot.IsInUse(x) : snapshot.IsUsedIn(x, environment)));

    private static IEnumerable<IGrouping<string, UncheckedItem>> FindMissing(Snapshot snapshot, string? environment) =>
        snapshot.UncheckedItems.Where(x => (x.Target.Kind == ItemKind.Vm) && ((environment == null) || (x.Environment == environment))).GroupBy(x => EnvironmentTags.Normalize(x.Target.Name), StringComparer.Ordinal);

    private static bool RunsSomething(Snapshot snapshot, string name) => snapshot.Usage.IsVm(EnvironmentTags.Normalize(name));

    private static VmSystem? CreateSystem(BuildMatches matches, DateOnly today, int soonDays)
    {
        if (matches.OperatingSystem is not { } system)
        {
            return null;
        }

        var match = matches.Matches.Where(x => x.Component == system).Select(x => x.Match).FirstOrDefault();
        return new VmSystem(match?.Product.Name ?? system.Name, system.Version, match == null ? SupportState.NotKnown : SupportViews.GetState(match, today, soonDays), match?.Release?.Security.LastDay);
    }
}
