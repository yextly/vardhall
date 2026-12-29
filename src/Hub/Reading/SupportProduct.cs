using System.Globalization;
using Yextly.Vardhall.Web.Client.Contracts;
using V1 = Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Hub.Reading;

/// <summary>All the support dates of one plugin.</summary>
/// <param name="Products">Everything it knows.</param>
/// <param name="Problems">What is missing or old in it, in words for the reader of a page.</param>
/// <param name="Stamp">The same for the same content.</param>
internal sealed record SupportAnswer(IReadOnlyList<SupportProduct> Products, IReadOnlyList<string> Problems, string Stamp)
{
    /// <param name="source">The name of the plugin.</param>
    public SupportAnswer From(string source) => this with { Products = [.. Products.Select(x => x with { Releases = [.. x.Releases.Select(r => r with { Source = source })] })] };
}

/// <param name="LastDay">The last day with support. Null when it is not known, or not decided yet.</param>
/// <param name="HasEnded">Only counts without a day.</param>
internal readonly record struct SupportEnd(DateOnly? LastDay, bool HasEnded)
{
    /// <returns>Null when nothing is said.</returns>
    /// <exception cref="FormatException">The day is none.</exception>
    public static SupportEnd? Create(V1.SupportEnd? end) => end == null ? null
        : end.LastDay.Length == 0 ? new SupportEnd(null, end.HasEnded)
        : new SupportEnd(DateOnly.ParseExact(end.LastDay, "yyyy-MM-dd", CultureInfo.InvariantCulture), end.HasEnded);
}

/// <summary>A line of versions that is supported together, such as 24.04 of Ubuntu.</summary>
internal sealed record SupportRelease
{
    public required string Version { get; init; }

    public required string Name { get; init; }

    public SupportEnd? Active { get; init; }

    /// <summary>This one decides.</summary>
    public required SupportEnd Security { get; init; }

    /// <summary>Has to be bought or turned on, so it is only shown.</summary>
    public SupportEnd? Extended { get; init; }

    public required string LatestVersion { get; init; }

    /// <summary>The release notes of the latest version.</summary>
    public string? NotesLink { get; init; }

    /// <summary>From the list of the user, and not from a plugin.</summary>
    public bool IsOwn { get; init; }

    /// <summary>The name of the plugin that says it. Null for the list of the user.</summary>
    public string? Source { get; init; }

    /// <summary>From the day, because a flag was true only when the data was made. The last day itself still has support.</summary>
    /// <param name="today">In UTC.</param>
    /// <param name="soonDays">So many days before its last day, it ends soon.</param>
    public SupportState GetState(DateOnly today, int soonDays) =>
        Security.LastDay is not { } day ? Security.HasEnded ? SupportState.Ended : SupportState.Supported
        : day < today ? SupportState.Ended
        : day.DayNumber - today.DayNumber <= soonDays ? SupportState.EndsSoon
        : SupportState.Supported;
}

internal sealed record SupportProduct
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    /// <summary>What identifies it, as <see cref="SupportKeys"/> writes it.</summary>
    public required IReadOnlyList<string> Keys { get; init; }

    public required IReadOnlyList<SupportRelease> Releases { get; init; }

    /// <summary>Where the maker says how long versions are supported.</summary>
    public string? PolicyLink { get; init; }

    /// <summary>The page of the source about the product.</summary>
    public string? SourceLink { get; init; }

    /// <exception cref="FormatException">Something in it makes no sense.</exception>
    public static SupportProduct Create(V1.LifecycleProduct product)
    {
        ArgumentNullException.ThrowIfNull(product);

        return new SupportProduct
        {
            Id = product.Id.Length == 0 ? throw new FormatException("A product has no id.") : product.Id,
            Name = product.Name.Length == 0 ? product.Id : product.Name,
            Keys = [.. SupportKeys.Get(product).Distinct(StringComparer.Ordinal)],
            Releases = product.Releases.DistinctBy(x => x.Version, StringComparer.OrdinalIgnoreCase).Count() == product.Releases.Count
                ? [.. product.Releases.Select(Create)]
                : throw new FormatException("Two releases of a product have the same version."),
            PolicyLink = ReadLink(product.PolicyLink),
            SourceLink = ReadLink(product.SourceLink),
        };
    }

    /// <summary>Finds the release line of a version. The longest one wins, so 4.8.1 is not taken for 4.8.</summary>
    /// <returns>Null when there is none, or nobody can say which one it is.</returns>
    public SupportRelease? FindRelease(string version)
    {
        ArgumentNullException.ThrowIfNull(version);

        // The name of some lines is no version, such as 2022 of Windows Server for 10.0.20348
        if (Releases.Where(x => IsInLine(version, x.Version)).MaxBy(x => x.Version.Length) is { } release)
        {
            return release;
        }

        // Several lines can have the same one, such as the editions of Windows, and end years apart
        var longest = Releases.Where(x => (x.LatestVersion.Length > 0) && IsInLine(version, x.LatestVersion)).GroupBy(x => x.LatestVersion.Length).MaxBy(x => x.Key);
        return longest?.DistinctBy(x => (x.Security, x.Extended)).Count() == 1 ? longest.First() : null;
    }

    private static SupportRelease Create(V1.LifecycleRelease release) => new()
    {
        Version = release.Version.Length == 0 ? throw new FormatException("A release has no version.") : release.Version,
        Name = release.Name.Length == 0 ? release.Version : release.Name,
        Active = SupportEnd.Create(release.ActiveSupport),
        Security = SupportEnd.Create(release.SecuritySupport) ?? throw new FormatException("A release does not say whether it is supported."),
        Extended = SupportEnd.Create(release.ExtendedSupport),
        LatestVersion = release.LatestVersion,
        NotesLink = ReadLink(release.ReleaseNotesLink),
    };

    // It comes from others and becomes a link on a page, so "javascript:" must not get through. A bad link is no reason to lose the dates
    internal static string? ReadLink(string link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps) && (uri.UserInfo.Length == 0) ? uri.AbsoluteUri : null;

    private static bool IsInLine(string version, string line) =>
        version.StartsWith(line, StringComparison.OrdinalIgnoreCase)
        // OpenSSL counts the fixes of 1.1.1 with letters
        && ((version.Length == line.Length) || version[line.Length] is '.' or '-' or '+' or '~' or '_' || (char.IsAsciiDigit(line[^1]) && char.IsAsciiLetter(version[line.Length])));
}
