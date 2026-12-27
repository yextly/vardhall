using System.Collections.Concurrent;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;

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
    public required IReadOnlyList<Finding> Findings { get; init; }

    public required IReadOnlyDictionary<Guid, BuildCheck> Builds { get; init; }

    public required ILookup<Guid, UncheckedComponent> Unchecked { get; init; }

    /// <summary>What is missing in it, in words for the reader of a page.</summary>
    public required IReadOnlyList<string> Problems { get; init; }

    /// <summary>A build that got a new SBOM after this answer is not known in it. What was found in the old one stays.</summary>
    public FindingsAnswer WithoutNewer(IReadOnlyDictionary<Guid, DateTimeOffset?> imports, DateTimeOffset readAt) =>
        this with { Builds = Builds.Where(x => !(imports.GetValueOrDefault(x.Key) > readAt)).ToDictionary() };
}

/// <param name="IsChecked">The plugin looked for vulnerabilities in this build.</param>
/// <param name="KnowsUnchecked">It can tell which components it did not check.</param>
internal readonly record struct BuildCheck(bool IsChecked, bool KnowsUnchecked);

/// <summary>A complete answer, with its age.</summary>
internal sealed record Dated<T>(T Content, DateTimeOffset ReadAt);
