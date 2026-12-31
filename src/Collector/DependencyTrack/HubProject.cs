using Yextly.Vardhall.Collector.Environments;

namespace Yextly.Vardhall.Collector.DependencyTrack;

/// <summary>A build stored in Dependency-Track.</summary>
internal sealed record HubProject
{
    public required Guid Uuid { get; init; }

    public required string Name { get; init; }

    public string? Version { get; init; }

    public required bool IsContainer { get; init; }

    /// <summary>Lists what is delivered together, instead of the content of one build.</summary>
    public bool IsBundle { get; init; }

    /// <summary>A Kubernetes cluster, with its nodes and the parts of Kubernetes itself.</summary>
    public bool IsCluster { get; init; }

    /// <summary>A server, virtual or physical. It has one SBOM and no version.</summary>
    public bool IsVm { get; init; }

    /// <summary>The hub does not know what it is, because no SBOM was ever imported. A failed upload leaves such an entry.</summary>
    public bool IsEmpty { get; init; }

    public required bool IsLatest { get; init; }

    public required bool IsActive { get; init; }

    /// <summary>When its last SBOM was imported. Null when it has none.</summary>
    public DateTimeOffset? LastImport { get; init; }

    /// <summary>When Dependency-Track last looked for vulnerabilities in it. Null when it never did.</summary>
    public DateTimeOffset? LastAnalysis { get; init; }

    /// <summary>Whether Dependency-Track looked at the last SBOM, and not only at an earlier one.</summary>
    public bool IsAnalyzed => LastAnalysis >= LastImport;

    public required IReadOnlyList<string> Tags { get; init; }

    public ItemKind Kind => IsBundle ? ItemKind.Bundle : IsContainer ? ItemKind.Container : IsCluster ? ItemKind.Cluster : IsVm ? ItemKind.Vm : ItemKind.Application;

    /// <summary>Everything that is nothing of the above.</summary>
    public bool IsApplication => Kind == ItemKind.Application;

    /// <summary>The same for all the versions of a product. Two kinds can have the same name. Two clusters can have names that differ only in their case, and each runs its own release.</summary>
    public (ItemKind Kind, string Name) ProductKey => (Kind, IsCluster ? Name : Name.ToUpperInvariant());

    public override string ToString() => IsVm ? Name : $"{Name}:{Version}";
}
