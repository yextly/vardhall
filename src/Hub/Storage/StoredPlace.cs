using Yextly.Vardhall.Collector.Environments;

namespace Yextly.Vardhall.Hub.Storage;

/// <summary>An environment, a cluster or a VM where something runs.</summary>
internal sealed class StoredPlace
{
    public required Guid Id { get; init; }

    public required ItemKind Kind { get; set; }

    /// <summary>In small letters.</summary>
    public required string Name { get; init; }

    /// <summary>False when it comes from a tag, which does not say whether it is an environment or a cluster.</summary>
    public required bool IsKindKnown { get; set; }

    /// <summary>What the last list of containers says about its own time.</summary>
    public DateTimeOffset? LastFile { get; set; }

    public List<StoredLink> Links { get; init; } = [];
}

/// <summary>Something that runs there.</summary>
internal sealed class StoredLink
{
    public required Guid Id { get; init; }

    public Guid PlaceId { get; init; }

    public required ItemKind Kind { get; init; }

    public required string Name { get; init; }

    /// <summary>Null for a cluster and a VM.</summary>
    public string? Version { get; init; }

    /// <summary>When it was certainly so. Null when that is not known.</summary>
    public DateTimeOffset? DataFrom { get; set; }

    public required DateTimeOffset RenewedAt { get; set; }

    /// <summary>The key, or Vardhall itself.</summary>
    public required string RenewedBy { get; set; }

    public required DateTimeOffset EndsAt { get; set; }

    /// <summary>Since when the pages say that it ends. Null when they do not.</summary>
    public DateTimeOffset? AnnouncedAt { get; set; }
}
