using Yextly.Vardhall.Hub.FalseAlarms;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Views;

internal static class FalseAlarmView
{
    /// <summary>What each check found, in all the active builds.</summary>
    public static IReadOnlyList<FalseAlarmCheckStatus> Create(Snapshot snapshot, FalseAlarmSettings settings)
    {
        int? Count(FindingGroup group, FalseAlarmCheck check) =>
            snapshot.Findings == null ? null : snapshot.GetFindings(group).Where(x => snapshot.GetEvidence(x)?.Check == check).DistinctBy(FindingKey.Create).Count();

        return [.. settings.Modes.OrderBy(x => x.Key).Select(x => new FalseAlarmCheckStatus(x.Key, x.Value, Count(FindingGroup.FalseAlarm, x.Key), Count(FindingGroup.Open, x.Key)))];
    }
}
