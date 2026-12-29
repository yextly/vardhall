using System.Collections.Concurrent;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.FalseAlarms;

namespace Yextly.Vardhall.Hub.Reading;

/// <summary>All the builds, as the inventory gave them.</summary>
internal sealed record InventoryAnswer(IReadOnlyList<HubProject> Projects, IReadOnlyList<Bundle> Bundles)
{
    /// <summary>The components of the builds that somebody opened.</summary>
    public ConcurrentDictionary<Guid, IReadOnlyList<BuildComponent>> Components { get; } = [];

    /// <summary>The files that contain the components somebody looked at, by package URL. Null when they are not known.</summary>
    public ConcurrentDictionary<string, Lazy<Task<IReadOnlyList<(Guid Build, string Path)>?>>> Files { get; } = new(StringComparer.Ordinal);
}

/// <summary>Everything that one plugin found.</summary>
internal sealed record FindingsAnswer
{
    /// <summary>The name of the plugin, for people.</summary>
    public string Plugin { get; init; } = "";

    public required IReadOnlyList<Finding> Findings { get; init; }

    public required IReadOnlyDictionary<Guid, BuildCheck> Builds { get; init; }

    public required ILookup<Guid, UncheckedComponent> Unchecked { get; init; }

    /// <summary>What is missing in it, in words for the reader of a page.</summary>
    public required IReadOnlyList<string> Problems { get; init; }

    /// <summary>The plugin cannot be reached, and confirmed this answer too long ago. It can miss what attackers use since then.</summary>
    public bool IsTooOld { get; init; }

    /// <summary>A build that got a new SBOM after this answer is not known in it. What was found in the old one stays.</summary>
    public FindingsAnswer WithoutNewer(IReadOnlyDictionary<Guid, DateTimeOffset?> imports, DateTimeOffset readAt) =>
        this with { Builds = Builds.Where(x => !(imports.GetValueOrDefault(x.Key) > readAt)).ToDictionary() };
}

/// <summary>What the makers fixed, as one plugin gave it.</summary>
/// <param name="Fixes">For which release and package, and which number.</param>
/// <param name="Problems">What is missing or old in it, in words for the reader of a page.</param>
internal sealed record FixesAnswer(IReadOnlyList<(string Release, string Package, string Number, KnownFix Fix)> Fixes, IReadOnlyList<string> Problems);

/// <summary>What all the plugins together said about fixes, in one reading.</summary>
/// <param name="Catalog">Empty when no plugin ever answered.</param>
/// <param name="Problems">What is missing or old, in words for the reader of a page.</param>
/// <param name="ConfirmedAt">Since when nobody confirmed the oldest part of the catalog. Null when it is empty.</param>
/// <param name="MaximumAge">What the plugins were asked for. Null when nobody was asked.</param>
internal sealed record FixesReading(FixCatalog Catalog, IReadOnlyList<Problem> Problems, DateTimeOffset? ConfirmedAt = null, TimeSpan? MaximumAge = null)
{
    public static FixesReading None { get; } = new(new FixCatalog([]), []);
}

/// <summary>Where a finding is counted.</summary>
internal enum FindingGroup
{
    Open,
    Decided,
    FalseAlarm,

    /// <summary>An exception for the product counts for it.</summary>
    Covered,

    /// <summary>A rule says that it is not urgent.</summary>
    SetAside,

    /// <summary>Only to ask for a list. The rule for low risk only counts and would set it aside, so it is open.</summary>
    WouldSetAside,
}

/// <param name="IsChecked">The plugin looked for vulnerabilities in this build.</param>
/// <param name="KnowsUnchecked">It can tell which components it did not check.</param>
internal readonly record struct BuildCheck(bool IsChecked, bool KnowsUnchecked);

/// <summary>A complete answer, with its age.</summary>
internal sealed record Dated<T>(T Content, DateTimeOffset ReadAt);
