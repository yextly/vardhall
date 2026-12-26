using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Collector.Environments;

/// <summary>What is delivered together: containers, and the applications inside each of them. Described in docs/wiki/Bundle-SBOMs.md.</summary>
internal sealed record Bundle
{
    public required HubProject Project { get; init; }

    /// <summary>The applications of each container. Empty for a container without any.</summary>
    public required IReadOnlyDictionary<ContainerReference, IReadOnlySet<ApplicationReference>> Containers { get; init; }
}
