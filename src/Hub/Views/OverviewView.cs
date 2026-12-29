using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Views;

internal static class OverviewView
{
    public const int MaximumMissing = 100;

    private const int TopFindings = 5;

    public static Overview Create(Snapshot snapshot, InstanceLimits limits, DateTimeOffset now)
    {
        var ages = snapshot.Environments.Select(x => (Name: x, Age: EnvironmentView.GetAge(snapshot, limits, x, now))).ToList();
        // A bundle has no content of its own, and counting it would count its containers twice
        var builds = snapshot.Projects.Where(x => !x.IsBundle && Snapshot.HasSbom(x)).ToList();
        var used = builds.Where(snapshot.IsInUse).ToList();
        var findings = FindingViews.Summarize(snapshot).Where(x => x.Use == FindingUse.InUse).ToList();
        var missing = MissingBuilds.Find(snapshot);
        var (notChecked, notIdentified) = snapshot.CountUnchecked(used);

        var hasUnknown = snapshot.HasUnknownInUse();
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
            Environments = snapshot.Environments.Count,
            OldEnvironments = [.. ages.Where(x => x.Age.IsOld).OrderBy(x => x.Age.From).Select(x => x.Name)],
            EnvironmentsOfUnknownAge = ages.Count(x => x.Age.From == null),
            BuildsInUse = used.Count,
            ActiveBuilds = builds.Count(x => x.IsActive),
            ObsoleteBuilds = builds.Count(x => !x.IsActive),
            ImportedInLastDay = snapshot.Projects.Count(x => x.LastImport > snapshot.ReadAt.AddDays(-1)),
            EmptyEntries = [.. snapshot.Projects.Where(x => !Snapshot.HasSbom(x)).Select(x => x.ToString()).Order(StringComparer.OrdinalIgnoreCase)],
            MissingTotal = missing.Count,
            Missing = [.. missing.Take(MaximumMissing)],
            NotCheckedComponents = notChecked,
            NotIdentifiedComponents = notIdentified,
        };
    }
}
