using System.Text.RegularExpressions;

namespace Yextly.Vardhall.Collector.Images;

/// <summary>
/// A Linux distribution that builds .NET itself names the runtime after its own version, such as
/// Microsoft.NETCore.App.Runtime.ubuntu.26.04-x64. Vulnerabilities are published for the package on nuget.org, which has
/// the name of the portable platform.
/// </summary>
internal static partial class RuntimePackageName
{
    /// <summary>Returns the package URL on nuget.org, or null when the component is not a runtime built by a distribution.</summary>
    public static string? FindPublishedPurl(string purl)
    {
        var match = DistributionRuntimeRegex().Match(purl);
        if (!match.Success)
        {
            return null;
        }

        var platform = match.Groups["distribution"].Value.Equals("alpine", StringComparison.OrdinalIgnoreCase) ? "linux-musl" : "linux";
        return $"pkg:nuget/{match.Groups["name"].Value}.{platform}-{match.Groups["architecture"].Value}@{match.Groups["version"].Value}";
    }

    // Only known distributions: a wrong platform would give vulnerabilities of another package
    [GeneratedRegex(
        @"^pkg:nuget/(?<name>Microsoft\.(NETCore|AspNetCore)\.App\.Runtime)\.(?<distribution>ubuntu|debian|rhel|centos|fedora|almalinux|rocky|alpine)(\.[0-9.]+)?-(?<architecture>[a-z0-9]+)@(?<version>[^?#]+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DistributionRuntimeRegex();
}
