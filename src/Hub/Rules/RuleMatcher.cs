using System.IO.Enumeration;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Rules;

/// <summary>Says which findings in one reading a rule matches. The order of the rules has no meaning, because each is asked alone.</summary>
internal sealed class RuleMatcher
{
    // The same vulnerability is in many builds, and each limit of a rule asks all of these
    private readonly Lazy<List<Finding>> _different;
    private readonly RuleLimits _limits;
    private readonly Func<Finding, ProductName?> _getProduct;
    private readonly DateOnly _today;
    // A rule asks each component once, and there are many more findings than components
    private readonly ILookup<(string Name, string? Type), Finding> _byComponent;
    private readonly Dictionary<Severity, LinkedNumbers> _atLeast = [];
    private readonly Dictionary<double, LinkedNumbers> _likely = [];
    private readonly Lazy<LinkedNumbers> _rated;
    private readonly Lazy<LinkedNumbers> _withLikelihood;

    /// <param name="all">What the sources say. The worst values come from all of it.</param>
    /// <param name="candidates">Those of them that a rule can still be about.</param>
    /// <param name="limits">What no rule sets aside.</param>
    /// <param name="getProduct">Null when it belongs to none.</param>
    /// <param name="today">In UTC.</param>
    public RuleMatcher(IReadOnlyCollection<Finding> all, IEnumerable<Finding> candidates, RuleLimits limits, Func<Finding, ProductName?> getProduct, DateOnly today)
    {
        (_limits, _getProduct, _today) = (limits, getProduct, today);
        _different = new(() => [.. all.DistinctBy(x => (x.Vulnerability.Id, string.Join('\n', x.Vulnerability.Names), x.Vulnerability.Severity, x.Vulnerability.Likelihood))]);
        _byComponent = candidates.ToLookup(x => (x.Component.Name, x.Component.Type));
        _rated = new(() => Find(x => x.GetRating().Severity != Severity.Unassigned));
        _withLikelihood = new(() => Find(x => x.Likelihood != null));
    }

    /// <returns>What the rule matches, what it could be about if more was known, and what only attackers keep it from.</returns>
    public (IReadOnlyList<Finding> Matching, IReadOnlyList<Finding> Missing, IReadOnlyList<Finding> Attacked) Match(RuleScope scope)
    {
        List<Finding> matching = [];
        List<Finding> missing = [];
        List<Finding> attacked = [];
        if (HasEnded(scope, _today))
        {
            return (matching, missing, attacked);
        }

        var products = scope.Products?.Select(GetKey).ToHashSet();
        foreach (var finding in _byComponent.Where(x => IsAbout(scope, x.Key.Name, x.Key.Type)).SelectMany(x => x))
        {
            if ((products != null) && !((_getProduct(finding) is { } product) && products.Contains(GetKey(product))))
            {
                continue;
            }

            var (isMatching, isMissing, isAttacked) = scope.Effect == RuleEffect.SetAside ? AskToSetAside(scope, finding) : AskForUrgent(scope, finding.Vulnerability);
            if (isMatching)
            {
                matching.Add(finding);
            }
            else if (isMissing)
            {
                missing.Add(finding);
            }
            else if (isAttacked)
            {
                attacked.Add(finding);
            }
        }

        return (matching, missing, attacked);
    }

    /// <summary>It still counts on its last day.</summary>
    public static bool HasEnded(RuleScope scope, DateOnly today) => scope.LastDay < today;

    private (bool IsMatching, bool IsMissing, bool IsAttacked) AskToSetAside(RuleScope scope, Finding finding)
    {
        // The worst value of all the linked records decides
        var isWorse = (scope.HighestSeverity < Severity.Critical) && IsAtLeast(finding.Vulnerability, scope.HighestSeverity.Value + 1);
        if (isWorse || (scope.LikelihoodBelowPercent is { } percent && IsLikely(finding.Vulnerability, percent)))
        {
            return (false, false, false);
        }

        return _limits.Allow(finding) ? (true, false, false) : (false, _limits.IsMissingValues(finding), _limits.WasAttacked(finding));
    }

    // It hides nothing, so one value that is known is enough
    private (bool IsMatching, bool IsMissing, bool IsAttacked) AskForUrgent(RuleScope scope, Vulnerability vulnerability)
    {
        bool? isSevere = (scope.LowestSeverity is not { } lowest) || IsAtLeast(vulnerability, lowest) ? true : _rated.Value.Include(vulnerability) ? false : null;
        bool? isLikely = (scope.LikelihoodFromPercent is not { } percent) || IsLikely(vulnerability, percent) ? true : _withLikelihood.Value.Include(vulnerability) ? false : null;
        return ((isSevere == true) && (isLikely == true), (isSevere != false) && (isLikely != false), false);
    }

    private bool IsAtLeast(Vulnerability vulnerability, Severity severity)
    {
        if (!_atLeast.TryGetValue(severity, out var numbers))
        {
            _atLeast.Add(severity, numbers = Find(x => x.GetRating().Severity >= severity));
        }

        return numbers.Include(vulnerability);
    }

    private bool IsLikely(Vulnerability vulnerability, double percent)
    {
        if (!_likely.TryGetValue(percent, out var numbers))
        {
            // As a double, 0.7 / 100 is less than 0.007
            var limit = (double)(RuleChecks.ToDecimal(percent) / 100);
            _likely.Add(percent, numbers = Find(x => x.Likelihood >= limit));
        }

        return numbers.Include(vulnerability);
    }

    private LinkedNumbers Find(Func<Vulnerability, bool> isTrue) => LinkedNumbers.Find(_different.Value, isTrue, isExplained: false);

    private static bool IsAbout(RuleScope scope, string name, string? type) =>
        ((scope.ComponentTypes == null) || ((type != null) && scope.ComponentTypes.Contains(type, StringComparer.OrdinalIgnoreCase)))
        && ((scope.ComponentNames == null) || scope.ComponentNames.Any(x => FileSystemName.MatchesSimpleExpression(x, name)));

    // As ProductKey of a build
    private static (BuildKind Kind, string Name) GetKey(ProductName product) => (product.Kind, product.Kind == BuildKind.Cluster ? product.Name : product.Name.ToUpperInvariant());
}
