using System.Text.RegularExpressions;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Kubernetes;

namespace Yextly.Vardhall.Hub.Reading;

/// <summary>Which releases of Kubernetes run. No plugin knows that, because it is never told what somebody uses.</summary>
internal static partial class KubernetesRelease
{
    /// <summary>The id of the platform whose releases these are.</summary>
    public const string Platform = "kubernetes";

    public static bool IsApi(ComponentName component) => component.Purl?.StartsWith(KubernetesApi.PurlPrefix, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>The lowest one of the newest SBOM of each cluster, and of what the user said.</summary>
    /// <returns>Null when nobody said it.</returns>
    public static Version? FindLowest(Snapshot snapshot, Version? configured)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        // After a failed upload, the newest entry is not known to be a cluster. Then the last one that was read counts too, and what runs now is not known
        var releases = snapshot.Projects
            .Where(x => x.IsCluster)
            // Dependency-Track keeps two names apart when only their case differs, so these are two clusters
            .GroupBy(x => x.Name, StringComparer.Ordinal)
            .SelectMany(x => x.Any(c => c.IsLatest) ? x.Where(c => c.IsLatest && c.IsActive).Select(c => ParseVersion(c.Version))
                : x.Where(c => c.IsActive).MaxBy(c => c.LastImport) is { } last ? [ParseVersion(last.Version), null]
                : [])
            .ToList();
        // A cluster that nobody can read could run the lowest one, and then too much would be called gone. Only the user can say that it does not
        return releases.Contains(null) && (configured == null) ? null : releases.Append(configured).Min();
    }

    /// <summary>Reads a release such as 1.33, v1.33 or 1.33.4. A fix never removes anything, so its number is left out.</summary>
    public static Version? Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Version.TryParse(text.StartsWith('v') ? text[1..] : text, out var version) && (version.Revision < 0) ? new Version(version.Major, version.Minor) : null;
    }

    private static Version? ParseVersion(string? text) => ClusterVersion().Match(text ?? "") is { Success: true } match ? Version.Parse(match.Groups[1].Value) : null;

    // The version of a cluster can say more, such as 1.33.4+k3s1. Another first number is no release, but could be a date
    [GeneratedRegex(@"\Av?(1\.[0-9]{1,4})(\.[0-9]+)?([-+].*)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex ClusterVersion();
}
