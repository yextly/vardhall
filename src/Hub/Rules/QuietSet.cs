using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Rules;

/// <summary>The vulnerabilities in one reading that <see cref="RuleKind.LowRisk"/> matches.</summary>
internal sealed class QuietSet
{
    // What is at least this likely is not quiet
    private readonly double _likely;
    private readonly RuleLimits? _limits;
    private readonly LinkedNumbers? _loud;
    private readonly LinkedNumbers? _knownAsLoud;

    private QuietSet(CheckMode mode, IReadOnlyCollection<Finding> findings, RuleLimits? limits, double likely)
    {
        (Mode, _limits, _likely) = (mode, limits, likely);
        if (mode == CheckMode.Off)
        {
            return;
        }

        // Every source counts, so the highest severity and the highest likelihood decide
        _loud = LinkedNumbers.Find(findings, x => (x.Likelihood >= _likely) || (!IsMild(x) && !RuleLimits.IsOnlyUnratedByDistribution(x)), isExplained: false);
        _knownAsLoud = LinkedNumbers.Find(findings, IsKnownAsLoud, isExplained: false);
    }

    public static QuietSet Off { get; } = new(CheckMode.Off, [], null, InstanceLimits.Default.LowRiskLikelihood);

    public CheckMode Mode { get; }

    /// <summary>A rule that is on cannot be used. It could say that something is urgent, so no other one sets anything aside.</summary>
    public bool IsStopped { get; private init; }

    /// <param name="findings">What the sources say.</param>
    /// <param name="mode">What the rule does.</param>
    /// <param name="limits">What it does not set aside, although it matches.</param>
    /// <param name="likely">What is at least this likely is not of low risk.</param>
    /// <param name="isStopped">Whether another rule that is on cannot be used.</param>
    public static QuietSet Create(IReadOnlyCollection<Finding> findings, CheckMode mode, RuleLimits limits, double likely, bool isStopped = false) => new(mode, findings, limits, likely) { IsStopped = isStopped };

    /// <summary>Whether the rule is about it, also while it only counts.</summary>
    public bool Matches(Finding finding) => (_loud != null) && !IsLoud(finding.Vulnerability) && !_loud.Include(finding.Vulnerability) && _limits!.Allow(finding);

    /// <summary>Whether it is of low or medium severity, and stays open only because a source does not say enough or did not look at the build.</summary>
    public bool IsMissingValues(Finding finding) =>
        (_knownAsLoud != null) && IsMild(finding.Vulnerability) && !IsKnownAsLoud(finding.Vulnerability) && !_knownAsLoud.Include(finding.Vulnerability) && !WasAttacked(finding) && !Matches(finding);

    /// <summary>Whether what attackers did before keeps it from the rule, also under a linked number.</summary>
    public bool IsKeptOpen(Finding finding) => (Mode != CheckMode.Off) && IsMild(finding.Vulnerability) && WasAttacked(finding);

    /// <summary>Whether attackers used it once, also under a linked number. It is known while the rule is off too.</summary>
    public bool WasAttacked(Finding finding) => _limits?.WasAttacked(finding) == true;

    private bool IsLoud(Vulnerability vulnerability) => (vulnerability.Likelihood >= _likely) || !IsMild(vulnerability);

    private bool IsKnownAsLoud(Vulnerability vulnerability) =>
        (vulnerability.IsExploited == true) || (vulnerability.Likelihood >= _likely) || (!IsMild(vulnerability) && (vulnerability.GetRating().Severity != Severity.Unassigned));

    private static bool IsMild(Vulnerability vulnerability) => vulnerability.GetRating().Severity is Severity.Low or Severity.Medium;
}
