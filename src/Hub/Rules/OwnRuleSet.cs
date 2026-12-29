using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Rules;

/// <summary>What the rules that people wrote and that are on do in one reading. Decisions, false alarms and exceptions come before them, and are not known here.</summary>
internal sealed class OwnRuleSet
{
    private readonly Dictionary<Finding, List<StoredRule>> _setAside = new(ReferenceEqualityComparer.Instance);
    // Two plugins can name the same component differently, and urgent wins for the whole line of a build
    private readonly Dictionary<(Guid Build, FindingKey Key), List<StoredRule>> _urgent = [];
    private readonly HashSet<Finding> _attacked = new(ReferenceEqualityComparer.Instance);

    private OwnRuleSet()
    {
    }

    public static OwnRuleSet Empty { get; } = new();

    /// <summary>Whether one of them sets something aside, or would when it matched.</summary>
    public bool CanSetAside { get; private init; }

    /// <param name="matcher">Asked about everything that was found.</param>
    /// <param name="rules">Those that are on. The order is the one of the pages.</param>
    public static OwnRuleSet Create(RuleMatcher matcher, IReadOnlyList<(StoredRule Rule, RuleScope Scope)> rules)
    {
        ArgumentNullException.ThrowIfNull(matcher);
        ArgumentNullException.ThrowIfNull(rules);

        var result = new OwnRuleSet { CanSetAside = rules.Any(x => x.Scope.Effect == RuleEffect.SetAside) };
        foreach (var (rule, scope) in rules)
        {
            var (matching, _, attacked) = matcher.Match(scope);
            result._attacked.UnionWith(attacked);
            foreach (var finding in matching)
            {
                if (scope.Effect == RuleEffect.SetAside)
                {
                    Add(result._setAside, finding, rule);
                }
                else
                {
                    Add(result._urgent, GetLine(finding), rule);
                }
            }
        }

        return result;

        static void Add<TKey>(Dictionary<TKey, List<StoredRule>> marked, TKey key, StoredRule rule) where TKey : notnull
        {
            if (!marked.TryGetValue(key, out var found))
            {
                marked.Add(key, found = []);
            }

            // Several plugins can report the same line
            if ((found.Count == 0) || (found[^1] != rule))
            {
                found.Add(rule);
            }
        }
    }

    /// <summary>The rules that set it aside. Empty when one marks it as urgent, because urgent always wins.</summary>
    public IReadOnlyList<StoredRule> FindSetAside(Finding finding) => _urgent.ContainsKey(GetLine(finding)) ? [] : FindMatching(finding);

    /// <summary>The same, whatever is urgent.</summary>
    public IReadOnlyList<StoredRule> FindMatching(Finding finding) => _setAside.GetValueOrDefault(finding) ?? [];

    /// <summary>Whether only what attackers did keeps one of them from setting it aside.</summary>
    public bool IsKeptOpen(Finding finding) => _attacked.Contains(finding);

    /// <summary>The rules that mark it as urgent.</summary>
    public IReadOnlyList<StoredRule> FindUrgent(Finding finding) => _urgent.GetValueOrDefault(GetLine(finding)) ?? [];

    private static (Guid Build, FindingKey Key) GetLine(Finding finding) => (finding.Project, FindingKey.Create(finding));
}
