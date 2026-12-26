using System.Collections.Concurrent;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;

namespace Yextly.Vardhall.Hub.Reading;

/// <summary>All the builds, as the inventory gave them.</summary>
internal sealed record InventoryAnswer(IReadOnlyList<HubProject> Projects, IReadOnlyList<Bundle> Bundles)
{
    /// <summary>The components of the builds that somebody opened.</summary>
    public ConcurrentDictionary<Guid, IReadOnlyList<BuildComponent>> Components { get; } = [];
}

/// <summary>Everything that one plugin found.</summary>
internal sealed record FindingsAnswer
{
    public required IReadOnlyList<Finding> Findings { get; init; }

    public required IReadOnlyDictionary<Guid, BuildCheck> Builds { get; init; }

    public required ILookup<Guid, UncheckedComponent> Unchecked { get; init; }

    /// <summary>What is missing in it, in words for the reader of a page.</summary>
    public required IReadOnlyList<string> Problems { get; init; }
}

/// <param name="IsChecked">The plugin looked for vulnerabilities in this build.</param>
/// <param name="KnowsUnchecked">It can tell which components it did not check.</param>
internal readonly record struct BuildCheck(bool IsChecked, bool KnowsUnchecked);

/// <summary>A complete answer, with its age.</summary>
internal sealed record Dated<T>(T Content, DateTimeOffset ReadAt);
