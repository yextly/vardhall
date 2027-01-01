using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Yextly.Vardhall.Collector.DependencyTrack;

/// <summary>
/// The numbers that OSV gives to the vulnerabilities of Linux distributions, such as UBUNTU-CVE-2026-1. OSV names the CVE number only as where it comes
/// from ("upstream"), and Dependency-Track 5.2.3 does not read that, so nothing but the number itself says that both are the same problem.
/// </summary>
internal static partial class DistributionNumber
{
    private static readonly string[] _distributions = ["UBUNTU", "DEBIAN", "ALPINE"];

    /// <returns>False for every other number, a CVE number included.</returns>
    public static bool TryGetCve(string number, [NotNullWhen(true)] out string? cve)
    {
        cve = Form().Match(number) is { Success: true } match ? match.Groups["cve"].Value.ToUpperInvariant() : null;
        return cve != null;
    }

    /// <summary>The numbers that the distributions can have for a CVE number.</summary>
    public static IEnumerable<string> GetAll(string cve) => _distributions.Select(x => $"{x}-{cve}");

    [GeneratedRegex(@"\A(UBUNTU|DEBIAN|ALPINE)-(?<cve>CVE-[0-9]{4}-[0-9]+)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Form();
}
