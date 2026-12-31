namespace Yextly.Vardhall.Collector.Environments;

/// <summary>What one environment or one VM runs, or what all environments of a cluster share.</summary>
internal sealed record EnvironmentSbom
{
    public required string Name { get; init; }

    /// <summary>Whether it is what all environments of a cluster share.</summary>
    public bool IsCluster { get; init; }

    /// <summary>Whether it is what runs on a VM.</summary>
    public bool IsVm { get; init; }

    /// <summary>The cluster of an environment. Null for a cluster, and for an environment without one.</summary>
    public string? Cluster { get; init; }

    public required DateTimeOffset Timestamp { get; init; }

    /// <summary>False when the organization could not read everything, so a container that is not listed may still be in use.</summary>
    public required bool IsComplete { get; init; }

    public required IReadOnlySet<ContainerReference> Containers { get; init; }
}
