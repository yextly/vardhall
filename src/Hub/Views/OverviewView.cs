using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Views;

internal static class OverviewView
{
    public const int MaximumMissing = 100;

    private const int TopFindings = 5;

    public static Overview Create(Snapshot snapshot)
    {
        var ends = (snapshot.Expiry?.Links ?? []).Select(x => (x.Place.Name, x.State, IsVm: x.Place.Kind == ItemKind.Vm)).Distinct().OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
        var ending = snapshot.Expiry == null ? [] : ExpiryView.FindEnding(snapshot.Expiry).ToList();
        // A bundle has no content of its own, and counting it would count its containers twice
        var builds = snapshot.Projects.Where(x => !x.IsBundle && Snapshot.HasSbom(x)).ToList();
        var used = builds.Where(snapshot.IsInUse).ToList();
        var findings = FindingViews.Summarize(snapshot).Where(x => x.Use == FindingUse.InUse).ToList();
        var missing = MissingBuilds.Find(snapshot);
        var hasUnknown = snapshot.HasUnknownInUse();
        // None is not zero when nothing that is in use has an SBOM
        var (notChecked, notIdentified) = (used.Count == 0) && hasUnknown ? (null, null) : snapshot.CountUnchecked(used);
        var isKnown = (snapshot.Findings != null) && ((findings.Count > 0) || !hasUnknown);

        return new Overview
        {
            // None is not zero while a build in use was not looked at
            FindingsInUse = isKnown ? findings.Count : null,
            UrgentInUse = isKnown ? findings.Count(x => x.IsUrgent) : null,
            WithoutLikelihoodInUse = isKnown ? findings.Count(x => !x.IsUrgent && (x.Likelihood == null)) : null,
            CanBeMore = isKnown && snapshot.CanHaveMoreInUse(),
            DecidedInUse = FindingViews.Summarize(snapshot, group: FindingGroup.Decided).Count(x => x.Use == FindingUse.InUse),
            NeedNewLookInUse = FindingViews.Summarize(snapshot, group: FindingGroup.Decided, needsNewLook: true).Count(x => x.Use == FindingUse.InUse),
            FalseAlarmsInUse = FindingViews.Summarize(snapshot, group: FindingGroup.FalseAlarm).Count(x => x.Use == FindingUse.InUse),
            CoveredInUse = FindingViews.Summarize(snapshot, group: FindingGroup.Covered).Count(x => x.Use == FindingUse.InUse),
            SetAsideInUse = FindingViews.Summarize(snapshot, group: FindingGroup.SetAside).Count(x => x.Use == FindingUse.InUse),
            Top = [.. findings.Take(TopFindings)],
            Environments = snapshot.ShownEnvironments.Count,
            EndingEnvironments = [.. ends.Where(x => (x.State == EndState.Soon) && !x.IsVm).Select(x => x.Name)],
            OverEnvironments = [.. ends.Where(x => (x.State == EndState.Over) && !x.IsVm).Select(x => x.Name)],
            EndingVms = [.. ends.Where(x => (x.State == EndState.Soon) && x.IsVm).Select(x => x.Name)],
            OverVms = [.. ends.Where(x => (x.State == EndState.Over) && x.IsVm).Select(x => x.Name)],
            Vms = VmView.Count(snapshot),
            OldVms = VmView.FindOld(snapshot),
            EndingBuilds = ending.Count(x => x.State == EndState.Soon),
            OverBuilds = ending.Count(x => x.State == EndState.Over),
            NextEnd = (snapshot.Expiry?.Links ?? []).Where(x => x.State == EndState.Soon).Select(x => (DateTimeOffset?)x.EndsAt).Concat(ending.Where(x => x.State == EndState.Soon).Select(x => x.EndsAt)).Min(),
            EnvironmentsOfUnknownAge = snapshot.ShownEnvironments.Count(x => EnvironmentView.GetAge(snapshot, x).From == null),
            BuildsInUse = used.Count,
            ActiveBuilds = builds.Count(x => x.IsActive),
            ObsoleteBuilds = builds.Count(x => !x.IsActive),
            ImportedInLastDay = snapshot.Projects.Count(x => x.LastImport > snapshot.ReadAt.AddDays(-1)),
            EmptyEntries = [.. snapshot.Projects.Where(x => !Snapshot.HasSbom(x)).Select(x => x.ToString()).Order(StringComparer.OrdinalIgnoreCase)],
            MissingTotal = missing.Count,
            Missing = [.. missing.Take(MaximumMissing).Select(x => MissingBuilds.Show(snapshot, x))],
            NotCheckedComponents = notChecked,
            NotIdentifiedComponents = notIdentified,
        };
    }
}
