using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Decisions;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Rules;

/// <summary>The vulnerabilities in one reading that <see cref="RuleKind.LowRisk"/> matches.</summary>
internal sealed class QuietSet
{
    /// <summary>What is at least this likely is not quiet.</summary>
    public const double Likely = 0.01;

    private readonly LinkedNumbers? _loud;
    private readonly LinkedNumbers? _knownAsLoud;
    private readonly LinkedNumbers? _remembered;
    private readonly HashSet<string> _rated = [];
    private readonly IReadOnlySet<string> _attacked = new HashSet<string>();

    private QuietSet(CheckMode mode) => Mode = mode;

    private QuietSet(CheckMode mode, IReadOnlyCollection<Finding> findings, IReadOnlySet<string> attacked)
        : this(mode)
    {
        _attacked = attacked;
        _remembered = LinkedNumbers.Find(findings, WasAttacked, isExplained: false);
        if (mode == CheckMode.Off)
        {
            return;
        }

        // Every source counts, so the highest severity and the highest likelihood decide. What attackers used is linked in the same way
        _loud = LinkedNumbers.Find(findings, x => IsLoud(x) || WasAttacked(x), isExplained: false);
        _knownAsLoud = LinkedNumbers.Find(findings, x => IsKnownAsLoud(x) || WasAttacked(x), isExplained: false);
        _rated = CoverSet.FindRated(findings);
    }

    public static QuietSet Off { get; } = new(CheckMode.Off);

    public CheckMode Mode { get; }

    /// <param name="findings">What the sources say.</param>
    /// <param name="mode">What the rule does.</param>
    /// <param name="attacked">The numbers of what attackers used once. It stays open, also when no source says it any more.</param>
    public static QuietSet Create(IReadOnlyCollection<Finding> findings, CheckMode mode, IReadOnlySet<string> attacked) => (mode == CheckMode.Off) && (attacked.Count == 0) ? Off : new QuietSet(mode, findings, attacked);

    /// <summary>Whether the rule is about it, also while it only counts.</summary>
    public bool Matches(Finding finding) =>
        (_loud != null) && _rated.Contains(finding.Vulnerability.Id) && !IsLoud(finding.Vulnerability) && !_loud.Include(finding.Vulnerability) && !WasAttacked(finding.Vulnerability);

    /// <summary>Whether it is of low or medium severity, and stays open only because a source does not say enough.</summary>
    public bool IsMissingValues(Finding finding) =>
        (_knownAsLoud != null) && !Matches(finding) && IsMild(finding.Vulnerability) && !IsKnownAsLoud(finding.Vulnerability) && !_knownAsLoud.Include(finding.Vulnerability) && !WasAttacked(finding.Vulnerability);

    /// <summary>Whether what attackers did before keeps it from the rule, also under a linked number.</summary>
    public bool IsKeptOpen(Finding finding) => (Mode != CheckMode.Off) && IsMild(finding.Vulnerability) && WasAttacked(finding);

    /// <summary>Whether attackers used it once, also under a linked number. It is known while the rule is off too.</summary>
    public bool WasAttacked(Finding finding) => (_remembered != null) && (WasAttacked(finding.Vulnerability) || _remembered.Include(finding.Vulnerability));

    // A record that names several CVE numbers is only about its own
    private bool WasAttacked(Vulnerability vulnerability) =>
        _attacked.Contains(vulnerability.Id) || vulnerability.Names.Any(x => (!Vulnerability.IsCve(vulnerability.Id) || !Vulnerability.IsCve(x)) && _attacked.Contains(x));

    // What a source does not say never makes it quiet
    private static bool IsLoud(Vulnerability vulnerability) => (vulnerability.IsExploited != false) || (vulnerability.Likelihood >= Likely) || !IsMild(vulnerability);

    private static bool IsKnownAsLoud(Vulnerability vulnerability) =>
        (vulnerability.IsExploited == true) || (vulnerability.Likelihood >= Likely) || (!IsMild(vulnerability) && (vulnerability.GetRating().Severity != Severity.Unassigned));

    private static bool IsMild(Vulnerability vulnerability) => vulnerability.GetRating().Severity is Severity.Low or Severity.Medium;
}
