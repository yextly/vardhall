using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Decisions;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Rules;

/// <summary>What no rule sets aside, whatever the rule says.</summary>
internal sealed class RuleLimits
{
    /// <summary>What is at least this likely is urgent.</summary>
    public const double Likely = CoverSet.Likely;

    /// <summary>The same for what is high or critical.</summary>
    public const double LikelyWhenSevere = 0.01;

    /// <summary>Since a source that cannot be reached confirmed its last answer. An older one can miss what attackers use since then.</summary>
    public static readonly TimeSpan MaximumAge = TimeSpan.FromDays(7);

    private readonly IReadOnlySet<Guid> _builds;
    private readonly IReadOnlySet<string> _attacked;
    private readonly LinkedNumbers _remembered;
    // Only for a rule that asks
    private readonly Lazy<LinkedNumbers> _unknown;
    private readonly Lazy<LinkedNumbers> _exploited;
    private readonly Lazy<HashSet<string>> _rated;
    private readonly Lazy<LinkedNumbers> _likely;
    private readonly Lazy<LinkedNumbers> _likelyWhenSevere;
    private readonly Lazy<LinkedNumbers> _severe;

    private RuleLimits(IReadOnlyCollection<Finding> findings, IReadOnlySet<string> attacked, IReadOnlySet<Guid> builds)
    {
        (_attacked, _builds) = (attacked, builds);
        _remembered = Find(WasAttacked);
        _unknown = new(() => Find(IsUnknownOrExploited));
        _exploited = new(() => Find(x => x.IsExploited == true));
        _rated = new(() => CoverSet.FindRated(findings));
        // One source can know the severity and another one the likelihood
        _likely = new(() => Find(x => x.Likelihood >= Likely));
        _likelyWhenSevere = new(() => Find(x => x.Likelihood >= LikelyWhenSevere));
        _severe = new(() => Find(x => x.GetRating().Severity >= Severity.High));

        LinkedNumbers Find(Func<Vulnerability, bool> isTrue) => LinkedNumbers.Find(findings, isTrue, isExplained: false);
    }

    /// <param name="findings">What the sources say.</param>
    /// <param name="attacked">The numbers of what attackers used once. It stays open, also when no source says it any more.</param>
    /// <param name="builds">The builds that every source looked at. Empty while a source is missing.</param>
    public static RuleLimits Create(IReadOnlyCollection<Finding> findings, IReadOnlySet<string> attacked, IReadOnlySet<Guid> builds) => new(findings, attacked, builds);

    /// <summary>Whether a rule can set it aside.</summary>
    public bool Allow(Finding finding)
    {
        var vulnerability = finding.Vulnerability;
        return _builds.Contains(finding.Project) && !WasAttacked(finding) && _rated.Value.Contains(vulnerability.Id) && !_unknown.Value.Include(vulnerability) && !IsUrgent(vulnerability);
    }

    /// <summary>Whether only a value that nobody knows, or a source that did not look at the build, keeps a rule from it.</summary>
    public bool IsMissingValues(Finding finding) => !Allow(finding) && !WasAttacked(finding) && !_exploited.Value.Include(finding.Vulnerability) && !IsUrgent(finding.Vulnerability);

    /// <summary>Whether attackers used it once, also under a linked number.</summary>
    public bool WasAttacked(Finding finding) => WasAttacked(finding.Vulnerability) || _remembered.Include(finding.Vulnerability);

    // What attackers use now is urgent too, and it is with what is not known
    private bool IsUrgent(Vulnerability vulnerability) =>
        _likely.Value.Include(vulnerability) || (_severe.Value.Include(vulnerability) && _likelyWhenSevere.Value.Include(vulnerability));

    // A record that names several CVE numbers is only about its own
    private bool WasAttacked(Vulnerability vulnerability) =>
        _attacked.Contains(vulnerability.Id) || vulnerability.Names.Any(x => (!Vulnerability.IsCve(vulnerability.Id) || !Vulnerability.IsCve(x)) && _attacked.Contains(x));

    private static bool IsUnknownOrExploited(Vulnerability vulnerability) => (vulnerability.IsExploited != false) || (vulnerability.GetRating().Severity == Severity.Unassigned);
}
