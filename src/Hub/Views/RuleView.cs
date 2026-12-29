using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Views;

internal static class RuleView
{
    /// <param name="snapshot">The reading.</param>
    /// <param name="rules">What somebody chose.</param>
    public static IReadOnlyList<RuleStatus> Create(Snapshot snapshot, IReadOnlyList<Rule> rules) =>
        [.. Enum.GetValues<RuleKind>().Select(kind =>
        {
            var rule = rules.FirstOrDefault(x => x.Kind == kind);
            // While it is off, nobody looked. While a source does not answer, or for too long, nothing is set aside, and that is not zero
            (int All, int InUse)? matching = (snapshot.RuleMode == CheckMode.Off) || (snapshot.Findings == null) || !snapshot.IsEnoughForRules ? null : CountLines(snapshot, snapshot.AllFindings!.Where(x => snapshot.MatchesLowRisk(x) && (snapshot.GetGroup(x) is FindingGroup.Open or FindingGroup.SetAside)));
            return new RuleStatus(kind, snapshot.RuleMode, matching?.All, matching?.InUse, rule?.ChangedBy, rule?.ChangedAt)
            {
                MissingValues = (snapshot.Findings ?? []).Where(snapshot.IsMissingValues).DistinctBy(FindingKey.Create).Count(),
            };
        })];

    /// <summary>As in the lists, where a line can be in many builds. What an exception holds in one environment can be in use in another.</summary>
    public static (int All, int InUse) CountLines(Snapshot snapshot, IEnumerable<Finding> findings)
    {
        var lines = findings.GroupBy(FindingKey.Create).Select(x => x.Any(f => snapshot.GetEnvironments(f, FindingGroup.Open).Any())).ToList();
        return (lines.Count, lines.Count(x => x));
    }
}
