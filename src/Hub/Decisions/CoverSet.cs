using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Hub.Views;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Decisions;

/// <summary>The vulnerabilities in one reading that belong to a product with an exception.</summary>
internal sealed class CoverSet
{
    /// <summary>What is at least this likely stays open, as what attackers use.</summary>
    public const double Likely = 0.1;

    private readonly Dictionary<Finding, IReadOnlyList<SupportException>> _exceptions = new(ReferenceEqualityComparer.Instance);

    private CoverSet()
    {
    }

    public static CoverSet Empty { get; } = new();

    /// <param name="snapshot">The reading.</param>
    /// <param name="report">Which components of its builds are which product.</param>
    /// <param name="exceptions">The ones that count now.</param>
    public static CoverSet Create(Snapshot snapshot, SupportReport report, IReadOnlyList<SupportException> exceptions)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(report);

        var result = new CoverSet();
        var byLine = exceptions.ToLookup(x => (x.Product, x.Line));
        var findings = snapshot.AllFindings ?? [];
        var dangerous = LinkedNumbers.Find(findings, IsDangerous, isExplained: false);
        var rated = FindRated(findings);

        foreach (var build in findings.GroupBy(x => x.Project))
        {
            if (!report.Builds.TryGetValue(build.Key, out var matches))
            {
                continue;
            }

            var project = snapshot.Find(build.Key)!;
            var environments = snapshot.GetEnvironments(project);
            var components = matches.Matches
                // Until the end, the maker still fixes them
                .Where(x => (x.Match.Release != null) && (SupportViews.GetState(x.Match, report.Today) == SupportState.Ended))
                .SelectMany(x => byLine[(x.Match.Product.Id, x.Match.Release!.Version)].Select(e => (x.Component.Key, Exception: e)))
                .Where(x => x.Exception.IsEverywhere || environments.Any(e => ExceptionRules.Includes(x.Exception, e)))
                .ToLookup(x => x.Key, x => x.Exception);

            foreach (var finding in build.Where(x => components.Contains(x.Component.Key) && rated.Contains(x.Vulnerability.Id) && !dangerous.Include(x.Vulnerability)))
            {
                result._exceptions.Add(finding, [.. components[finding.Component.Key].Distinct()]);
            }
        }

        return result;
    }

    /// <summary>The numbers with a likelihood.</summary>
    /// <remarks>One source is enough. Without any, nobody knows whether it is likely. The one of an advisory for several CVE numbers can be for another of them.</remarks>
    public static HashSet<string> FindRated(IEnumerable<Finding> findings) =>
        findings.Where(x => (x.Vulnerability.Likelihood != null) && (Vulnerability.ChooseIds(x.Vulnerability.Names).Count == 1)).Select(x => x.Vulnerability.Id).ToHashSet(StringComparer.Ordinal);

    /// <summary>The exceptions that count for a finding in at least one environment.</summary>
    public IReadOnlyList<SupportException> Find(Finding finding) => _exceptions.GetValueOrDefault(finding) ?? [];

    // What nobody says this of could be used by attackers
    private static bool IsDangerous(Vulnerability vulnerability) => (vulnerability.IsExploited != false) || (vulnerability.Likelihood >= Likely);
}
