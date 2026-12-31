using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Hub.Reading;

/// <param name="Product">What the component is.</param>
/// <param name="Release">Null when the product has no line for its version, or the SBOM has no version.</param>
internal sealed record SupportMatch(SupportProduct Product, SupportRelease? Release);

/// <summary>The support dates of all the sources together. The list of the user wins.</summary>
internal sealed class SupportCalendar
{
    private readonly Dictionary<string, List<SupportProduct>> _byKey = new(StringComparer.Ordinal);
    private readonly ILookup<string, Retirement> _retirements;
    private readonly bool _hasOwn;

    /// <param name="published">From the plugins. Of two that know the same product, the first one counts.</param>
    /// <param name="own">From the user.</param>
    /// <param name="platforms">From the plugins.</param>
    public SupportCalendar(IEnumerable<SupportProduct> published, IEnumerable<SupportProduct> own, IEnumerable<Platform> platforms)
    {
        ArgumentNullException.ThrowIfNull(published);
        ArgumentNullException.ThrowIfNull(own);

        List<SupportProduct> mine = [.. own];
        _hasOwn = mine.Count > 0;
        var myKeys = mine.SelectMany(x => x.Keys).ToHashSet(StringComparer.Ordinal);
        var myIds = mine.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // What the user says about an identifier replaces what others say, also when it is another product there
        var all = mine.Concat(published.Select(x => myIds.Contains(x.Id) ? x : x with { Keys = [.. x.Keys.Where(k => !myKeys.Contains(k))] }));
        Products = [.. all.GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase).Select(x => x.Aggregate(Merge))];

        Unused = [.. mine.Select(x => x.Id).Where(x => Products.Any(p => p.Id.Equals(x, StringComparison.OrdinalIgnoreCase) && (p.Keys.Count == 0)))];

        Platforms = [.. platforms];
        _retirements = Platforms.SelectMany(x => x.Retirements).ToLookup(x => x.Purl, StringComparer.OrdinalIgnoreCase);

        foreach (var product in Products)
        {
            foreach (var key in product.Keys)
            {
                if (!_byKey.TryGetValue(key, out var products))
                {
                    _byKey.Add(key, products = []);
                }

                products.Add(product);
            }
        }
    }

    public IReadOnlyList<SupportProduct> Products { get; }

    public IReadOnlyList<Platform> Platforms { get; }

    /// <summary>The products of the user that nothing identifies, so no component is ever one of them.</summary>
    public IReadOnlyList<string> Unused { get; }

    /// <summary>Whether the component is a part of a platform, and no product.</summary>
    public bool IsOfPlatform(ComponentName component)
    {
        ArgumentNullException.ThrowIfNull(component);
        // Without the plugin of Kubernetes, its APIs are still no products
        return KubernetesRelease.IsApi(component) || Platforms.Any(x => component.Purl?.StartsWith(x.Prefix, StringComparison.OrdinalIgnoreCase) == true);
    }

    public IEnumerable<Retirement> FindRetirements(ComponentName component)
    {
        ArgumentNullException.ThrowIfNull(component);
        return component.Purl is { } purl ? _retirements[purl] : [];
    }

    /// <returns>Empty when no source has dates for it. More than one when an identifier belongs to several products and all of them have such a version.</returns>
    public IReadOnlyList<SupportMatch> Find(BuildComponent component)
    {
        ArgumentNullException.ThrowIfNull(component);

        List<SupportProduct> products = [.. SupportKeys.Get(component).SelectMany(x => _byKey.GetValueOrDefault(x) ?? []).Distinct()];
        if (products.Count == 0)
        {
            return [];
        }

        var version = component.Name.Version.Trim();
        if ((version.Length > 1) && (version[0] is 'v' or 'V') && char.IsAsciiDigit(version[1]))
        {
            version = version[1..];
        }

        List<SupportMatch> matches = [.. products.Select(x => new SupportMatch(x, x.FindRelease(version)))];
        List<SupportMatch> known = [.. matches.Where(x => x.Release != null)];
        return known.Count > 0 ? known : [matches[0]];
    }

    /// <summary>Only what the user gave. That counts also for a package that its distribution looks after.</summary>
    public IReadOnlyList<SupportMatch> FindOwn(BuildComponent component) => !_hasOwn ? [] : [.. Find(component).Where(x => x.Release?.IsOwn == true)];

    private static SupportProduct Merge(SupportProduct first, SupportProduct second) => first with
    {
        Keys = [.. first.Keys.Union(second.Keys, StringComparer.Ordinal)],
        Name = first.Name == first.Id ? second.Name : first.Name,
        PolicyLink = first.PolicyLink ?? second.PolicyLink,
        SourceLink = first.SourceLink ?? second.SourceLink,
        Releases = [.. first.Releases.Select(x => Merge(x, second.Releases.FirstOrDefault(s => s.Version.Equals(x.Version, StringComparison.OrdinalIgnoreCase)))).UnionBy(second.Releases, x => x.Version, StringComparer.OrdinalIgnoreCase)],
    };

    // The dates are of the first one. The other one can still say how to find the line
    private static SupportRelease Merge(SupportRelease first, SupportRelease? second) => second == null ? first : first with
    {
        Name = first.Name == first.Version ? second.Name : first.Name,
        LatestVersion = first.LatestVersion.Length == 0 ? second.LatestVersion : first.LatestVersion,
        // The notes of the other one count only when they are about the same version
        NotesLink = first.NotesLink ?? ((first.LatestVersion.Length == 0) || (first.LatestVersion == second.LatestVersion) ? second.NotesLink : null),
    };
}
