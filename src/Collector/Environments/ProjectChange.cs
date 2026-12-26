using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Collector.Environments;

internal sealed record ProjectChange
{
    public required HubProject Project { get; init; }

    /// <summary>All the environment tags the build has to have.</summary>
    public required IReadOnlySet<string> Tags { get; init; }

    public required bool IsActive { get; init; }
}
