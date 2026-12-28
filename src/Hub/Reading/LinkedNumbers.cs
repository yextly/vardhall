using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Hub.Reading;

/// <summary>Something that is true for a vulnerability under every number that sources have for it. One CVE number never says anything about another one.</summary>
internal sealed class LinkedNumbers
{
    // What it is true for, among those that have a CVE number
    private readonly HashSet<string> _cves;
    // The numbers of the records that say it and have no CVE number, with those linked to them. Nobody knows which CVE number they mean, so it can be each one
    private readonly HashSet<string> _unassigned;
    // For what has no CVE number, so nobody knows which of them it is
    private readonly HashSet<string> _all;

    private LinkedNumbers(HashSet<string> cves, HashSet<string> unassigned, HashSet<string> all) => (_cves, _unassigned, _all) = (cves, unassigned, all);

    /// <summary>The numbers of what this is true for, with all that are linked to them.</summary>
    /// <param name="findings">What the sources say.</param>
    /// <param name="isTrue">Whether one record says it.</param>
    /// <param name="isExplained">Whether an advisory for several CVE numbers means only those that another record says it of. Otherwise it always means each of them.</param>
    /// <remarks>One source can know it while another does not say so, and has it under another number. A third one can be the only link between the two.</remarks>
    public static LinkedNumbers Find(IEnumerable<Finding> findings, Func<Vulnerability, bool> isTrue, bool isExplained = true)
    {
        ArgumentNullException.ThrowIfNull(findings);
        ArgumentNullException.ThrowIfNull(isTrue);

        List<Vulnerability> vulnerabilities = [.. findings.Select(x => x.Vulnerability).Distinct(ReferenceEqualityComparer.Instance).Cast<Vulnerability>()];
        var saying = vulnerabilities.Where(x => isTrue(x) && Vulnerability.IsCve(x.Id)).ToList();
        var cves = saying.Where(x => Vulnerability.ChooseIds(x.Names).Count == 1).Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // When only the advisory itself says it, it is true for each of its CVE numbers, because nobody knows which one is meant
        cves.UnionWith([.. saying.Where(x => !isExplained || !x.Names.Any(cves.Contains)).Select(x => x.Id)]);

        var unassigned = Follow(vulnerabilities, x => isTrue(x) && !Vulnerability.IsCve(x.Id), x => x.Names.Where(n => !Vulnerability.IsCve(n)));
        // The other records of the same CVE number do not need to know the link
        cves.UnionWith(vulnerabilities.Where(x => Vulnerability.IsCve(x.Id) && x.Names.Any(unassigned.Contains)).Select(x => x.Id));
        return new LinkedNumbers(cves, unassigned, Follow(vulnerabilities, isTrue, GetNumbers));
    }

    /// <summary>The numbers without a CVE number that belong to more than one of them, so they do not say which one is meant.</summary>
    public static IReadOnlySet<string> FindShared(IEnumerable<Finding> findings) =>
        findings.Select(x => x.Vulnerability)
            .SelectMany(x => x.Names.Where(n => !Vulnerability.IsCve(n)).SelectMany(n => x.Names.Where(Vulnerability.IsCve).Select(c => (Number: n.ToUpperInvariant(), Cve: c.ToUpperInvariant()))))
            .Distinct()
            .CountBy(x => x.Number)
            .Where(x => x.Value > 1)
            .Select(x => x.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    public bool Include(Vulnerability vulnerability) =>
        Vulnerability.IsCve(vulnerability.Id) ? _cves.Contains(vulnerability.Id) || vulnerability.Names.Any(_unassigned.Contains) : GetNumbers(vulnerability).Any(_all.Contains);

    private static HashSet<string> Follow(IEnumerable<Vulnerability> vulnerabilities, Func<Vulnerability, bool> isTrue, Func<Vulnerability, IEnumerable<string>> getNumbers)
    {
        var numbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<Vulnerability> left = [.. vulnerabilities];
        while (left.RemoveAll(x => (isTrue(x) || getNumbers(x).Any(numbers.Contains)) && Add(x)) > 0)
        {
        }

        return numbers;

        bool Add(Vulnerability vulnerability)
        {
            numbers.UnionWith(getNumbers(vulnerability));
            return true;
        }
    }

    private static IEnumerable<string> GetNumbers(Vulnerability vulnerability) => vulnerability.Names.Append(vulnerability.Id);
}
