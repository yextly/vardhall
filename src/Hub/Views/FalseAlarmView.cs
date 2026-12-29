using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.FalseAlarms;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Views;

internal static class FalseAlarmView
{
    /// <summary>What each check found, in all the active builds.</summary>
    public static IReadOnlyList<FalseAlarmCheckStatus> Create(Snapshot snapshot, FalseAlarmSettings settings)
    {
        IEnumerable<Finding> Find(FindingGroup group, FalseAlarmCheck check) => snapshot.GetFindings(group).Where(x => snapshot.GetEvidence(x)?.Check == check);
        int? Count(FindingGroup group, FalseAlarmCheck check) => snapshot.Findings == null ? null : Find(group, check).DistinctBy(FindingKey.Create).Count();
        int CountUnknown(FalseAlarmCheck check, CheckMode mode) =>
            (snapshot.Findings == null) || (mode != CheckMode.On) ? 0 : Find(FindingGroup.Open, check).Where(x => x.Vulnerability.IsExploited == null).DistinctBy(FindingKey.Create).Count();

        return [.. settings.Modes.OrderBy(x => x.Key).Select(x => new FalseAlarmCheckStatus(x.Key, x.Value, Count(FindingGroup.FalseAlarm, x.Key), Count(FindingGroup.Open, x.Key), CountUnknown(x.Key, x.Value))
        {
            HeldBack = snapshot.Findings == null ? 0 : Find(FindingGroup.Open, x.Key).Where(snapshot.IsHeldBack).DistinctBy(FindingKey.Create).Count(),
        })];
    }
}
