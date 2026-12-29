using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Rules;

/// <summary>Asks the rules once for each reading, and again when a rule changes. Otherwise every page would wait for it.</summary>
internal sealed class RuleCache
{
    private readonly Lock _lock = new();
    private Entry? _current;

    /// <param name="reading">What the sources say, without what somebody decided.</param>
    /// <param name="mode">What the rule for low risk does.</param>
    /// <param name="rules">Those that people wrote, that are on and that can be used.</param>
    /// <param name="attacked">The numbers of what attackers used once.</param>
    /// <param name="today">In UTC.</param>
    /// <param name="isStopped">Whether another rule that is on cannot be used.</param>
    public (QuietSet Quiet, OwnRuleSet Own) Get(Snapshot reading, CheckMode mode, IReadOnlyList<(StoredRule Rule, RuleScope Scope)> rules, IReadOnlySet<string> attacked, DateOnly today, bool isStopped)
    {
        ArgumentNullException.ThrowIfNull(reading);
        ArgumentNullException.ThrowIfNull(rules);

        Entry entry;
        lock (_lock)
        {
            // A change gives the row another version, also when only the name is another one
            var versions = rules.Select(x => (x.Rule.Id, x.Rule.Version)).ToList();
            if ((_current is not { } current)
                || (current.Reading != reading) || (current.Mode != mode) || (current.Today != today) || (current.IsStopped != isStopped)
                || !current.Rules.SequenceEqual(versions) || !current.Attacked.SetEquals(attacked))
            {
                _current = current = new Entry(reading, mode, versions, attacked, today, isStopped, new(() => Create(reading, mode, rules, attacked, today, isStopped)));
            }

            entry = current;
        }

        return entry.Sets.Value;
    }

    /// <summary>Forgets the reading, because no rule needs it any more.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _current = null;
        }
    }

    private static (QuietSet, OwnRuleSet) Create(Snapshot reading, CheckMode mode, IReadOnlyList<(StoredRule Rule, RuleScope Scope)> rules, IReadOnlySet<string> attacked, DateOnly today, bool isStopped)
    {
        var findings = reading.AllFindings ?? [];
        var setsAside = !isStopped && ((mode != CheckMode.Off) || rules.Any(x => x.Scope.Effect == RuleEffect.SetAside));
        var limits = RuleLimits.Create(findings, attacked, setsAside ? reading.GetBuildsForRules() : new HashSet<Guid>(), reading.Limits);
        return (
            QuietSet.Create(findings, mode, limits, reading.Limits.LowRiskLikelihood, isStopped),
            rules.Count == 0 ? OwnRuleSet.Empty : OwnRuleSet.Create(new RuleMatcher(findings, findings, limits, reading.GetProduct, today), rules));
    }

    private sealed record Entry(Snapshot Reading, CheckMode Mode, List<(Guid, uint)> Rules, IReadOnlySet<string> Attacked, DateOnly Today, bool IsStopped, Lazy<(QuietSet, OwnRuleSet)> Sets);
}
