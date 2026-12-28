using System.Text.RegularExpressions;

namespace Yextly.Vardhall.Collector.Clusters;

/// <summary>
/// Trivy names the parts of a cluster in its own way, such as pkg:k8s/k8s.io%2Fkubelet@1.34.2. Vulnerabilities and support dates are published
/// under the name of the project.
/// </summary>
internal sealed partial record PublishedClusterPart
{
    public const string ClusterType = "pkg:k8s/";

    private const string ContainerdName = "github.com/containerd/containerd";

    // All of them are released together with one version. Others with the same start, such as k8s.io/ingress-nginx, have versions of their own
    private static readonly HashSet<string> _kubernetes = new(StringComparer.Ordinal)
    {
        "k8s.io/kubernetes", "k8s.io/apiserver", "k8s.io/controller-manager", "k8s.io/kube-scheduler", "k8s.io/kube-proxy", "k8s.io/kubelet", "k8s.io/kubectl",
    };

    public required string Name { get; init; }

    public required string Version { get; init; }

    public required string Purl { get; init; }

    public required string Cpe { get; init; }

    /// <summary>Tells whether the package URL is of a part that this class should know.</summary>
    public static bool IsClusterPart(string purl) =>
        purl.StartsWith(ClusterType, StringComparison.Ordinal) || (Parse(purl) is { Type: "golang", Name: ContainerdName });

    /// <summary>Tells whether the package URL is of something that no recommended source knows by this name, such as CRI-O or an image.</summary>
    public static bool IsWithoutVulnerabilities(string purl)
    {
        ArgumentNullException.ThrowIfNull(purl);
        return purl.StartsWith("pkg:oci/", StringComparison.Ordinal) || (purl.StartsWith("pkg:golang/", StringComparison.Ordinal) && (Find(purl) == null));
    }

    /// <returns>Null when no published name is known.</returns>
    public static PublishedClusterPart? Find(string purl)
    {
        ArgumentNullException.ThrowIfNull(purl);

        return Parse(purl) switch
        {
            // An empty distribution is the one of the project itself. The others fix problems without a new version, except for the hotfixes of AKS
            { Type: "k8s", Distribution: "" or "upstream" or "aks" } part when _kubernetes.Contains(part.Name) && KubernetesVersion().Match(part.Version) is { Success: true } match =>
                Create("kubernetes", "kubernetes/kubernetes", "kubernetes:kubernetes", match.Groups[1].Value),
            { Type: "golang", Name: ContainerdName } part when ContainerdVersion().Match(part.Version) is { Success: true } match =>
                Create("containerd", "containerd/containerd", "linuxfoundation:containerd", match.Groups[1].Value),
            _ => null,
        };
    }

    private static PublishedClusterPart Create(string name, string repository, string product, string version) =>
        new() { Name = name, Version = version, Purl = $"pkg:github/{repository}@v{version}", Cpe = $"cpe:2.3:a:{product}:{version}:*:*:*:*:*:*:*" };

    private static (string Type, string Distribution, string Name, string Version)? Parse(string purl)
    {
        var match = PackageUrl().Match(purl);
        if (!match.Success)
        {
            return null;
        }

        // Trivy writes the slash inside a name as %2F, so the first one that is left ends the distribution
        var (type, path) = (match.Groups["type"].Value, match.Groups["path"].Value);
        var slash = type == "k8s" ? path.IndexOf('/', StringComparison.Ordinal) : -1;
        var hasDistribution = (slash > 0) && !path[..slash].Contains('.', StringComparison.Ordinal);
        return (type, hasDistribution ? path[..slash] : "", Uri.UnescapeDataString(hasDistribution ? path[(slash + 1)..] : path), Uri.UnescapeDataString(match.Groups["version"].Value));
    }

    [GeneratedRegex(@"\Apkg:(?<type>k8s|golang)/(?<path>[^@?#]+)@(?<version>[^?#]+)", RegexOptions.CultureInvariant)]
    private static partial Regex PackageUrl();

    // What follows a + is about the build, and a hotfix of AKS is based on the version before it. Anything else, such as -rc.1, is another version
    [GeneratedRegex(@"\Av?([0-9]+\.[0-9]+\.[0-9]+)(\+.+|-hotfix\..+)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex KubernetesVersion();

    // Linux distributions add their own number, such as 1.7.25-1
    [GeneratedRegex(@"\Av?([0-9]+\.[0-9]+\.[0-9]+)(\+.+|-[0-9]+)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex ContainerdVersion();
}
