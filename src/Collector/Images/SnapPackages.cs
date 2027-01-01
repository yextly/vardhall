using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Yextly.Vardhall.Collector.Images;

/// <summary>
/// The Ubuntu packages inside snaps. Syft 1.58.0 lists them without the release, and Dependency-Track then compares them with every release, so it
/// reports what was fixed long ago.
/// </summary>
internal sealed partial record SnapPackages
{
    private const string Ubuntu = "pkg:deb/ubuntu/";
    private const int LargestManifest = 4 * 1024 * 1024;

    /// <summary>The package URLs that got a release, as they are now.</summary>
    public required IReadOnlyList<string> Completed { get; init; }

    /// <summary>The snaps with packages whose release is not known.</summary>
    public required IReadOnlyList<string> Unknown { get; init; }

    /// <summary>The snaps with packages of a release that Ubuntu supports only with Pro, or not at all. They get no release.</summary>
    public required IReadOnlyList<string> Old { get; init; }

    /// <summary>Whether the files of the server were there to look.</summary>
    public required bool HasFiles { get; init; }

    /// <param name="bom">The SBOM of a server.</param>
    /// <param name="root">The folder with the files of the server, such as "/". Null when they are not here. Then only the release of the base snaps of Ubuntu is known.</param>
    /// <param name="today">Decides which releases are old.</param>
    public static SnapPackages AddReleases(JsonObject bom, DirectoryInfo? root, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(bom);

        var completed = new List<string>();
        var unknown = new SortedSet<string>(StringComparer.Ordinal);
        var old = new SortedSet<string>(StringComparer.Ordinal);
        var releases = new Dictionary<string, string?>(StringComparer.Ordinal);

        foreach (var component in ImageBomEnricher.Flatten(bom["components"] as JsonArray ?? []))
        {
            if ((component["purl"]?.GetValue<string>() is not { } purl) || !IsWithoutRelease(purl) || (FindSnap(component) is not { } place))
            {
                continue;
            }

            var snap = place.Groups["snap"].Value;
            var folder = place.Groups["folder"].Value;
            if (!releases.TryGetValue(folder, out var release))
            {
                releases[folder] = release = FindBaseRelease(snap) ?? (root == null ? null : ReadRelease(Path.Combine(root.FullName, folder, "snap", "manifest.yaml")));
            }

            if (release == null)
            {
                unknown.Add(snap);
            }
            else if (!IsSupported(release, today))
            {
                old.Add(snap);
            }
            else
            {
                var changed = $"{purl}{(purl.Contains('?', StringComparison.Ordinal) ? '&' : '?')}distro=ubuntu-{release}";
                component["purl"] = changed;
                completed.Add(changed);
            }
        }

        return new SnapPackages { Completed = completed, Unknown = [.. unknown], Old = [.. old], HasFiles = root != null };
    }

    private static bool IsWithoutRelease(string purl) =>
        purl.StartsWith(Ubuntu, StringComparison.Ordinal) && !purl.Contains('#', StringComparison.Ordinal) && !purl.Contains("distro=", StringComparison.Ordinal);

    private static Match? FindSnap(JsonObject component) => (component["properties"] as JsonArray ?? [])
        .OfType<JsonObject>()
        .Where(x => x["name"]?.GetValue<string>().StartsWith("syft:location:", StringComparison.Ordinal) == true)
        .Select(x => SnapFile().Match(x["value"]?.GetValue<string>() ?? ""))
        .FirstOrDefault(x => x.Success);

    // Ubuntu names them so since 2018. The first one had no number
    private static string? FindBaseRelease(string snap) => snap == "core" ? "16.04" : BaseSnap().Match(snap) is { Success: true } match ? $"{match.Groups["year"].Value}.04" : null;

    // Later, Ubuntu names all fixes as those of Pro, such as "esm-infra/focal". Dependency-Track 5.2.3 finds them only for a package without a release,
    // and a false alarm is better than a problem that nobody sees. Before, that is so only for some packages of "universe", as on the server itself
    private static bool IsSupported(string release, DateOnly today)
    {
        var start = DateOnly.ParseExact(release, "yy.MM", CultureInfo.InvariantCulture);
        return today < ((start.Month == 4) && (start.Year % 2 == 0) ? start.AddYears(5).AddMonths(2) : start.AddMonths(9));
    }

    /// <summary>Reads where the packages come from: the system that built the snap. Its base can be another one.</summary>
    /// <returns>Null also when the file cannot be used. Only this snap is not known then.</returns>
    private static string? ReadRelease(string manifest)
    {
        try
        {
            var settings = ReadSettings(ReadText(manifest));
            return settings.TryGetValue("snapcraft-os-release-id", out var system) || settings.ContainsKey("snapcraft-os-release-version-id")
                ? (system == "ubuntu") && settings.TryGetValue("snapcraft-os-release-version-id", out var version) && Version().IsMatch(version) ? version : null
                : settings.TryGetValue("base", out var name) ? FindBaseRelease(name) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or YamlException or ArgumentException or InvalidOperationException)
        {
            // The parser does not turn all of its errors into a YamlException
            return null;
        }
    }

    // Who made the snap also made this file, or what it links to
    private static string ReadText(string path)
    {
        using var file = File.OpenRead(path);
        var content = new byte[LargestManifest];
        var length = file.ReadAtLeast(content, content.Length, throwOnEndOfStream: false);
        return length < content.Length ? Encoding.UTF8.GetString(content, 0, length) : throw new IOException("The file is too large.");
    }

    // Only the texts at the top
    private static Dictionary<string, string> ReadSettings(string text)
    {
        var settings = new Dictionary<string, string>(StringComparer.Ordinal);
        var parser = new Parser(new StringReader(text));
        parser.Consume<StreamStart>();
        if (!parser.TryConsume<DocumentStart>(out _) || !parser.TryConsume<MappingStart>(out _))
        {
            return settings;
        }

        while (!parser.TryConsume<MappingEnd>(out _))
        {
            var name = parser.TryConsume<Scalar>(out var key) ? key.Value : null;
            if (name == null)
            {
                parser.SkipThisAndNestedEvents();
            }

            if ((name != null) && parser.TryConsume<Scalar>(out var value))
            {
                settings[name] = value.Value;
            }
            else
            {
                parser.SkipThisAndNestedEvents();
            }
        }

        return settings;
    }

    // Nothing else of a path in the SBOM is used to open a file. After "_" is the name of a second installation
    [GeneratedRegex(@"\A/?(?<folder>(var/lib/snapd/)?snap/(?<snap>[a-z0-9-]+)(_[a-z0-9]+)?/x?[0-9]+)/", RegexOptions.CultureInvariant)]
    private static partial Regex SnapFile();

    [GeneratedRegex(@"\Acore(?<year>[0-9]{2})\z", RegexOptions.CultureInvariant)]
    private static partial Regex BaseSnap();

    [GeneratedRegex(@"\A[0-9]{2}\.(0[1-9]|1[0-2])\z", RegexOptions.CultureInvariant)]
    private static partial Regex Version();
}
