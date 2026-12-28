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
        var dangerous = FindDangerous([.. findings.Select(x => x.Vulnerability).Distinct(ReferenceEqualityComparer.Instance).Cast<Vulnerability>()]);
        // One source with a likelihood is enough. Without any, nobody knows whether it is likely
        var rated = findings.Where(x => x.Vulnerability.Likelihood != null).Select(x => x.Vulnerability.Id).ToHashSet(StringComparer.Ordinal);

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

            foreach (var finding in build.Where(x => components.Contains(x.Component.Key) && rated.Contains(x.Vulnerability.Id) && !GetNumbers(x.Vulnerability).Any(dangerous.Contains)))
            {
                result._exceptions.Add(finding, [.. components[finding.Component.Key].Distinct()]);
            }
        }

        return result;
    }

    /// <summary>The exceptions that count for a finding in at least one environment.</summary>
    public IReadOnlyList<SupportException> Find(Finding finding) => _exceptions.GetValueOrDefault(finding) ?? [];

    // One source can know that attackers use it while another does not say so, and has it under another number. A third one can be the only link between the two
    private static HashSet<string> FindDangerous(List<Vulnerability> vulnerabilities)
    {
        var numbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (vulnerabilities.RemoveAll(x => (IsDangerous(x) || GetNumbers(x).Any(numbers.Contains)) && Add(x)) > 0)
        {
        }

        return numbers;

        bool Add(Vulnerability vulnerability)
        {
            numbers.UnionWith(GetNumbers(vulnerability));
            return true;
        }
    }

    private static IEnumerable<string> GetNumbers(Vulnerability vulnerability) => vulnerability.Names.Append(vulnerability.Id);

    // What nobody says this of could be used by attackers
    private static bool IsDangerous(Vulnerability vulnerability) => (vulnerability.IsExploited != false) || (vulnerability.Likelihood >= Likely);
}
