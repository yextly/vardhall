using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Yextly.Vardhall.Collector.Settings;

/// <summary>Which packages Dependency-Track compares by their name, with the data that the settings load. It never says so itself, and shows the others like safe ones.</summary>
internal static class ComparedPackages
{
    /// <summary>In the expression of a policy, this becomes the list of how the package URLs of these packages start. It is no valid expression, so an older version cannot use it by mistake.</summary>
    public const string Placeholder = "$COMPARED_PACKAGES";

    private const string Source = "vuln-data-source/osv";
    private const string NvdSource = "vuln-data-source/nvd";
    private const string Analyzer = "vuln-analyzer/internal";

    private static readonly JsonSerializerOptions _readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // The parts of a cluster that Vardhall gives a CPE
    private static readonly string[] _clusterParts = ["pkg:github/kubernetes/kubernetes@", "pkg:github/containerd/containerd@"];

    // Images have SBOMs of their own, and the other parts of a cluster are reported on their own
    private static readonly string[] _others = ["pkg:k8s/", "pkg:oci/", "pkg:docker/"];

    // As in the records of OSV. The packages of a missing ecosystem count as not compared: it has no package URLs, only ones that Dependency-Track 5.2.3
    // cannot use (openEuler), or only some packages of a type that others have too (OSS-Fuzz, Red Hat Lightwell)
    private static readonly Dictionary<string, string[]> _types = new(StringComparer.Ordinal)
    {
        ["AlmaLinux"] = ["pkg:rpm/almalinux/"],
        ["Alpaquita"] = ["pkg:apk/alpaquita/"],
        ["Alpine"] = ["pkg:apk/alpine/"],
        ["Azure Linux"] = ["pkg:rpm/azure-linux/"],
        ["BellSoft Hardened Containers"] = ["pkg:apk/bellsoft-hardened-containers/"],
        ["Bitnami"] = ["pkg:bitnami/"],
        ["Chainguard"] = ["pkg:apk/chainguard/"],
        ["CleanStart"] = ["pkg:apk/cleanstart/"],
        ["ConanCenter"] = ["pkg:conan/"],
        ["CRAN"] = ["pkg:cran/"],
        ["crates.io"] = ["pkg:cargo/"],
        ["Debian"] = ["pkg:deb/debian/"],
        ["Docker Hardened Images"] = ["pkg:apk/dhi/", "pkg:deb/dhi/"],
        ["Echo"] = ["pkg:deb/echo/"],
        ["Go"] = ["pkg:golang/"],
        ["Hackage"] = ["pkg:hackage/"],
        ["Hex"] = ["pkg:hex/"],
        ["Julia"] = ["pkg:julia/"],
        ["Mageia"] = ["pkg:rpm/mageia/"],
        ["Maven"] = ["pkg:maven/"],
        ["MinimOS"] = ["pkg:apk/minimos/"],
        ["npm"] = ["pkg:npm/"],
        ["NuGet"] = ["pkg:nuget/"],
        ["opam"] = ["pkg:opam/"],
        ["openSUSE"] = ["pkg:rpm/opensuse/"],
        ["Packagist"] = ["pkg:composer/"],
        ["Pub"] = ["pkg:pub/"],
        ["PyPI"] = ["pkg:pypi/"],
        ["Red Hat"] = ["pkg:rpm/redhat/"],
        ["Rocky Linux"] = ["pkg:rpm/rocky-linux/"],
        ["RubyGems"] = ["pkg:gem/"],
        ["SUSE"] = ["pkg:rpm/suse/"],
        ["SwiftURL"] = ["pkg:swift/"],
        ["TuxCare"] = ["pkg:deb/tuxcare/", "pkg:rpm/tuxcare/"],
        ["Ubuntu"] = ["pkg:deb/ubuntu/"],
        ["Wolfi"] = ["pkg:apk/wolfi/"],
    };

    /// <param name="expression">The expression of a policy.</param>
    /// <param name="extensions">The settings by "extension point/extension".</param>
    public static string Insert(string expression, IReadOnlyList<KeyValuePair<string, JsonObject>> extensions)
    {
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentNullException.ThrowIfNull(extensions);

        if (!expression.Contains(Placeholder, StringComparison.Ordinal))
        {
            return expression;
        }

        if (IsOff(extensions, Analyzer))
        {
            return Write(expression, _others);
        }

        var others = IsOff(extensions, NvdSource) ? _others : [.. _clusterParts, .. _others];
        if (IsOff(extensions, Source))
        {
            return Write(expression, others);
        }

        // Without them, nobody knows what Dependency-Track has loaded
        var source = Find(extensions, Source);
        if (!JsonNode.DeepEquals(source?["enabled"], true) || (source?["ecosystems"] is not JsonArray ecosystems))
        {
            throw new CollectionException($"A policy with {Placeholder} needs \"enabled\" and \"ecosystems\" of {Source} in the same file.");
        }

        return Write(expression, ecosystems
            // One release of a distribution is "Ubuntu:24.04:LTS"
            .Select(x => x!.GetValue<string>().Split(':')[0])
            .Distinct(StringComparer.Ordinal)
            .SelectMany(x => _types.GetValueOrDefault(x) ?? [])
            .Concat(others));
    }

    private static JsonObject? Find(IReadOnlyList<KeyValuePair<string, JsonObject>> extensions, string name) => extensions.FirstOrDefault(x => x.Key == name).Value;

    private static bool IsOff(IReadOnlyList<KeyValuePair<string, JsonObject>> extensions, string name) => JsonNode.DeepEquals(Find(extensions, name)?["enabled"], false);

    private static string Write(string expression, IEnumerable<string> packages) =>
        expression.Replace(Placeholder, new JsonArray([.. packages.Select(x => JsonValue.Create(x))]).ToJsonString(_readable), StringComparison.Ordinal);
}
