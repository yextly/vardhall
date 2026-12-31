namespace Yextly.Vardhall.Web.Client.Contracts;

public sealed record ProductList
{
    public required IReadOnlyList<Product> Applications { get; init; }

    public required IReadOnlyList<Product> Containers { get; init; }

    public IReadOnlyList<Product> Clusters { get; init; } = [];

    public IReadOnlyList<Product> Vms { get; init; } = [];

    public required IReadOnlyList<BundleSummary> Bundles { get; init; }
}

/// <summary>All the versions of an application or a container.</summary>
public sealed record Product
{
    public required string Name { get; init; }

    /// <summary>Null when no build is marked as the newest.</summary>
    public BuildLink? Newest { get; init; }

    public DateTimeOffset? NewestImportedAt { get; init; }

    public required int Environments { get; init; }

    public required int VersionsInUse { get; init; }

    /// <summary>The version in the most environments.</summary>
    public BuildLink? MostUsed { get; init; }

    public required int? FindingsInUse { get; init; }

    public required int? FindingsInNewest { get; init; }
}

public sealed record BundleSummary
{
    public required BuildLink Build { get; init; }

    public required bool IsLatest { get; init; }

    public required IReadOnlyList<BuildLink> Applications { get; init; }

    public required int Containers { get; init; }

    /// <summary>The environments that use all its containers. Null when the hub has no SBOM of one of them, because then it cannot tell.</summary>
    public required int? Environments { get; init; }
}
