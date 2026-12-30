using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Collector.Environments;

internal sealed record ProjectChange
{
    public required HubProject Project { get; init; }

    /// <summary>All the environments that the tags of the build have to name.</summary>
    public required IReadOnlySet<string> Tags { get; init; }

    public required bool IsActive { get; init; }
}
