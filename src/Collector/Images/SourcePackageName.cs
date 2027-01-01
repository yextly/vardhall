using System.Text.RegularExpressions;

namespace Yextly.Vardhall.Collector.Images;

/// <summary>
/// The source package that an installed one was built from. Ubuntu, Debian and Alpine publish vulnerabilities for the source, such as dotnet10, and
/// Syft names what is installed, such as dotnet-runtime-10.0.
/// </summary>
internal sealed partial record SourcePackageName
{
    /// <summary>The type of the package URL, such as deb.</summary>
    public required string Type { get; init; }

    /// <summary>Such as ubuntu.</summary>
    public required string Distribution { get; init; }

    public required string Name { get; init; }

    public required string Version { get; init; }

    /// <summary>Such as ubuntu-24.04. Null when Syft did not know it.</summary>
    public string? Release { get; init; }

    public string Purl =>
        $"pkg:{Type}/{Distribution}/{Uri.EscapeDataString(Name)}@{Uri.EscapeDataString(Version)}?arch=source{(Release == null ? "" : $"&distro={Uri.EscapeDataString(Release)}")}";

    /// <summary>The installed package as if it were its own source. That is how it is searched without an addition.</summary>
    /// <returns>Null for a package that is not from Ubuntu, Debian or Alpine.</returns>
    public static SourcePackageName? FindInstalled(string purl) => Parse(purl)?.Installed;

    /// <returns>Null for a package that is not from Ubuntu, Debian or Alpine, or without a source of another name.</returns>
    public static SourcePackageName? FindSource(string purl)
    {
        if (Parse(purl) is not ({ } installed, { Length: > 0 } source))
        {
            return null;
        }

        // The version is there only when it is not the one of the installed package
        var separator = source.IndexOf('@', StringComparison.Ordinal);
        return separator < 0
            ? installed with { Name = source }
            : (separator > 0) && (separator < source.Length - 1) ? installed with { Name = source[..separator], Version = source[(separator + 1)..] } : null;
    }

    /// <summary>What the distribution publishes the fixes for: the source, or the package itself when it has the name and the version of its source.</summary>
    /// <returns>Null also when the source cannot be read.</returns>
    public static SourcePackageName? FindOrigin(string purl) => Parse(purl) is { Source: null, Installed: var installed } ? installed : FindSource(purl);

    private static (SourcePackageName Installed, string? Source)? Parse(string purl)
    {
        ArgumentNullException.ThrowIfNull(purl);

        var match = PackageUrl().Match(purl);
        if (!match.Success)
        {
            return null;
        }

        string? Get(string name) => match.Groups["qualifiers"].Value
            .Split('&')
            .Where(x => x.StartsWith($"{name}=", StringComparison.Ordinal))
            .Select(x => Uri.UnescapeDataString(x[(name.Length + 1)..]))
            .FirstOrDefault(x => x.Length > 0);

        var installed = new SourcePackageName
        {
            Type = match.Groups["type"].Value,
            Distribution = match.Groups["distribution"].Value,
            Name = Uri.UnescapeDataString(match.Groups["name"].Value),
            Version = Uri.UnescapeDataString(match.Groups["version"].Value),
            Release = Get("distro"),
        };
        return (installed, Get("upstream"));
    }

    [GeneratedRegex(@"\Apkg:((?<type>deb)/(?<distribution>ubuntu|debian)|(?<type>apk)/(?<distribution>alpine))/(?<name>[^/@?#]+)@(?<version>[^?#]+)(\?(?<qualifiers>[^#]*))?", RegexOptions.CultureInvariant)]
    private static partial Regex PackageUrl();
}
