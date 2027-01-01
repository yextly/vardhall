using System.Text.RegularExpressions;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.FalseAlarms;

/// <summary>Decides whether a maker proves that a finding is wrong. Whatever is missing or unclear is no proof.</summary>
internal static partial class FalseAlarmRules
{
    // The patches of a distribution and the previews are what NVD does not know. The other sources are the makers themselves, or use their data
    private const string Source = "NVD";

    /// <returns>Null when there is no proof.</returns>
    public static Evidence? Find(Finding finding, FixCatalog fixes)
    {
        ArgumentNullException.ThrowIfNull(finding);
        ArgumentNullException.ThrowIfNull(fixes);

        return (finding.Vulnerability.Source == Source) && Vulnerability.IsCve(finding.Vulnerability.Name) ? FindUbuntu(finding, fixes) ?? FindDotNet(finding, fixes) : null;
    }

    /// <summary>What was built together. A server can have another version of it inside a snap. An SBOM can list it under several names, and each source reports another one of them.</summary>
    public static string GetOrigin(Finding finding)
    {
        ArgumentNullException.ThrowIfNull(finding);

        return finding.SourcePackage is { } package ? $"{package.Release}/{package.Name}@{package.Version}"
            : Runtime().Match(finding.Component.Purl ?? "") is { Success: true } runtime ? $"{runtime.Groups["framework"].Value}@{finding.Component.Version}"
            : finding.Component.Key;
    }

    private static Evidence? FindUbuntu(Finding finding, FixCatalog fixes)
    {
        if ((finding.SourcePackage is not { } package) || !package.Release.StartsWith("ubuntu-", StringComparison.Ordinal))
        {
            return null;
        }

        var known = fixes.Find(package.Release, package.Name, finding.Vulnerability.Name);
        // Another number before the colon means that one of them is not the version of the source
        if ((known.Count == 0) || known.Any(x => (DebianVersion.GetEpoch(x.Version) != DebianVersion.GetEpoch(package.Version)) || (DebianVersion.Compare(package.Version, x.Version) is not >= 0)))
        {
            return null;
        }

        var last = known.Aggregate((x, y) => DebianVersion.Compare(x.Version, y.Version) >= 0 ? x : y);
        // A package of another repository has the same name and often a newer version, but not the patch of Canonical
        if (DebianVersion.GetUpstream(package.Version) != DebianVersion.GetUpstream(last.Version))
        {
            return null;
        }

        return new Evidence(
            FalseAlarmCheck.UbuntuFixed,
            $"Canonical fixed it in version {last.Version} of {package.Name} for Ubuntu {package.Release["ubuntu-".Length..]}. Installed is {package.Version}.",
            last.Link,
            last.Plugin);
    }

    private static Evidence? FindDotNet(Finding finding, FixCatalog fixes)
    {
        if ((finding.HasOnlyPreviews != true) || (Runtime().Match(finding.Component.Purl ?? "") is not { Success: true } runtime) || !Version.TryParse(finding.Component.Version, out var installed))
        {
            return null;
        }

        var known = fixes.Find($"dotnet-{installed.ToString(2)}", runtime.Groups["framework"].Value, finding.Vulnerability.Name);
        // A preview has the number of the final version, and is before it
        if ((known.Count == 0) || known.Any(x => !Version.TryParse(x.Version.Split('-')[0], out var version) || (version > installed)))
        {
            return null;
        }

        return new Evidence(
            FalseAlarmCheck.DotNetPreviews,
            $"NVD lists only previews of {finding.Component.Version}. Microsoft fixed it in {string.Join(" and ", known.Select(x => x.Version).Distinct().Order(StringComparer.Ordinal))}, and installed is the final version.",
            known.Select(x => x.Link).OfType<string>().LastOrDefault(),
            known[0].Plugin);
    }

    [GeneratedRegex(@"\Apkg:nuget/(runtimepack\.)?(?<framework>Microsoft\.(NETCore|AspNetCore)\.App)\.Runtime\.[^@/]+@", RegexOptions.CultureInvariant)]
    private static partial Regex Runtime();
}

/// <summary>Why a finding is a false alarm.</summary>
/// <param name="Check">What found it.</param>
/// <param name="Text">The proof, for people.</param>
/// <param name="Link">Where the maker says it. Null when there is none.</param>
/// <param name="Plugin">The name of the plugin with the data.</param>
internal sealed record Evidence(FalseAlarmCheck Check, string Text, string? Link, string Plugin);
