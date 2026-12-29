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
            var matching = (snapshot.RuleMode == CheckMode.Off) || (snapshot.Findings == null) || !snapshot.IsEnoughForRules ? null : FindingViews.Summarize(snapshot, group: FindingGroup.SetAside).ToList();
            return new RuleStatus(kind, snapshot.RuleMode, matching?.Count, matching?.Count(x => x.Use == FindingUse.InUse), rule?.ChangedBy, rule?.ChangedAt)
            {
                MissingValues = (snapshot.Findings ?? []).Where(snapshot.IsMissingValues).DistinctBy(FindingKey.Create).Count(),
            };
        })];
}
