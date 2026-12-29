using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Rules;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Views;

/// <summary>What the rules that somebody wrote match.</summary>
internal static class OwnRuleView
{
    private const int MaximumExamples = 5;

    public static IReadOnlyList<OwnRuleInfo> Create(RuleReading reading, RuleDirectory directory)
    {
        var snapshot = reading.Snapshot;
        var count = CreateCounter(reading);
        return [.. reading.Rules.Select(rule =>
        {
            var scope = rule.KnownMode == null ? null : RuleJson.Read(rule.Scope);
            var hasEnded = (scope != null) && RuleMatcher.HasEnded(scope, reading.Today);
            return new OwnRuleInfo
            {
                Id = rule.Id,
                Version = rule.Version,
                Name = rule.Name,
                Reason = rule.Reason,
                Scope = scope,
                Mode = rule.KnownMode,
                IsOn = rule.IsOn,
                File = directory.FindFile(rule.Source),
                Protects = (rule.KnownMode == CheckMode.On) && (scope?.Effect == RuleEffect.Urgent) && !hasEnded && (snapshot.Findings != null) && snapshot.IsEnoughForRules
                    ? RuleView.CountLines(snapshot, snapshot.Findings.Where(x => snapshot.IsOpenOnlyBecauseOf(rule, x))).All
                    : null,
                HasEnded = hasEnded,
                Counts = (scope == null) || hasEnded || (rule.Mode == Storage.StoredRule.Off) ? null : count(scope),
                ChangedBy = rule.ChangedBy,
                ChangedAt = rule.ChangedAt,
            };
        })];
    }

    /// <summary>The same for a rule that is not saved.</summary>
    public static RuleCounts Count(RuleReading reading, RuleScope scope) => CreateCounter(reading)(scope);

    private static Func<RuleScope, RuleCounts> CreateCounter(RuleReading reading)
    {
        var snapshot = reading.Snapshot;
        // What nobody can say is not zero
        if ((snapshot.Findings == null) || !snapshot.IsEnoughForRules)
        {
            return _ => new RuleCounts(null, null, 0, []);
        }

        var all = snapshot.AllFindings!;
        // A decision, a false alarm and an exception come first. What another rule sets aside is in both numbers
        var matcher = new RuleMatcher(all, all.Where(x => snapshot.GetGroup(x) is FindingGroup.Open or FindingGroup.SetAside), reading.Limits, snapshot.GetProduct, reading.Today);
        return scope =>
        {
            var (matching, missing, _) = matcher.Match(scope);
            if (scope.Effect == RuleEffect.SetAside)
            {
                // Only a decision closes what attackers used once, and what another rule marks as urgent stays open
                (matching, missing) = ([.. matching.Where(CanSetAside)], [.. missing.Where(CanSetAside)]);
            }

            var lines = matching.GroupBy(FindingKey.Create).Select(x => (x.Key, IsInUse: x.Any(f => snapshot.GetEnvironments(f, FindingGroup.Open).Any()), Worst: x.Max(f => f.Vulnerability.GetRating().Severity))).ToList();
            return new RuleCounts(
                lines.Count,
                lines.Count(x => x.IsInUse),
                missing.Select(FindingKey.Create).Except(lines.Select(x => x.Key)).Count(),
                [.. lines.OrderByDescending(x => x.IsInUse).ThenByDescending(x => x.Worst).ThenBy(x => x.Key.Component, StringComparer.Ordinal).ThenBy(x => x.Key.Vulnerability, StringComparer.Ordinal).Take(MaximumExamples).Select(x => new RuleExample(x.Key.Vulnerability, x.Key.Component))]);
        };

        bool CanSetAside(Finding finding) => !snapshot.RemembersAttacks(finding) && !snapshot.HasUrgentRule(finding);
    }
}
