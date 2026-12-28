using System.Collections.Frozen;

namespace Yextly.Vardhall.Hub.FalseAlarms;

/// <param name="Version">The first version with the fix.</param>
/// <param name="Link">Where the maker says it. Null when there is no address that a page can show.</param>
/// <param name="Plugin">The name of the plugin that knows it.</param>
internal sealed record KnownFix(string Version, string? Link, string Plugin);

/// <summary>In which version the makers fixed which vulnerability.</summary>
internal sealed class FixCatalog
{
    private readonly FrozenDictionary<(string Release, string Package, string Number), KnownFix[]> _fixes;

    public FixCatalog(IEnumerable<(string Release, string Package, string Number, KnownFix Fix)> fixes) =>
        _fixes = fixes.GroupBy(x => (x.Release, x.Package, x.Number.ToUpperInvariant()), x => x.Fix).ToFrozenDictionary(x => x.Key, x => x.ToArray());

    public bool IsEmpty => _fixes.Count == 0;

    /// <summary>All of them, because a version needs every one. Empty when nobody says that it is fixed.</summary>
    public IReadOnlyList<KnownFix> Find(string release, string package, string number) => _fixes.GetValueOrDefault((release, package, number.ToUpperInvariant())) ?? [];
}
