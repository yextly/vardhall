namespace Yextly.Vardhall.Collector.Environments;

/// <summary>A container as an environment lists it: the repository with its registry, and the tag.</summary>
internal sealed record ContainerReference
{
    public required string Name { get; init; }

    public required string Version { get; init; }

    public override string ToString() => $"{Name}:{Version}";
}
