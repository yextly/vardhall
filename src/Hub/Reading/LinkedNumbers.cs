using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Hub.Reading;

/// <summary>The numbers of the same vulnerability in different sources.</summary>
internal static class LinkedNumbers
{
    /// <summary>The numbers of what this is true for, with all that are linked to them.</summary>
    /// <remarks>One source can know it while another does not say so, and has it under another number. A third one can be the only link between the two.</remarks>
    public static HashSet<string> Find(IEnumerable<Finding> findings, Func<Vulnerability, bool> isTrue)
    {
        ArgumentNullException.ThrowIfNull(findings);
        ArgumentNullException.ThrowIfNull(isTrue);

        var numbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<Vulnerability> vulnerabilities = [.. findings.Select(x => x.Vulnerability).Distinct(ReferenceEqualityComparer.Instance).Cast<Vulnerability>()];
        while (vulnerabilities.RemoveAll(x => (isTrue(x) || HasAny(x, numbers)) && Add(x)) > 0)
        {
        }

        return numbers;

        bool Add(Vulnerability vulnerability)
        {
            numbers.UnionWith(GetNumbers(vulnerability));
            return true;
        }
    }

    public static bool HasAny(Vulnerability vulnerability, IReadOnlySet<string> numbers) => GetNumbers(vulnerability).Any(numbers.Contains);

    private static IEnumerable<string> GetNumbers(Vulnerability vulnerability) => vulnerability.Names.Append(vulnerability.Id);
}
