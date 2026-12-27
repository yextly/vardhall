namespace Yextly.Vardhall.Web.Client.Contracts;

/// <summary>What needs attention is first.</summary>
public enum ApiState
{
    /// <summary>The lowest release of Kubernetes that somebody runs does not have it any more.</summary>
    Gone,

    /// <summary>The release that removes it is known.</summary>
    Leaving,

    /// <summary>No removal is announced.</summary>
    Deprecated,
}

/// <summary>One version of an API of Kubernetes. The releases are written as 1.25.</summary>
public sealed record ApiEntry
{
    /// <summary>Such as policy/v1beta1 PodDisruptionBudget.</summary>
    public required string Name { get; init; }

    public required string Kind { get; init; }

    public required ApiState State { get; init; }

    public string? DeprecatedIn { get; init; }

    /// <summary>The first release without it. Null when no removal is announced.</summary>
    public string? RemovedIn { get; init; }

    /// <summary>Such as policy/v1. Null when there is none.</summary>
    public string? Replacement { get; init; }

    public string? ReplacementSince { get; init; }
}

public sealed record ApiSummary
{
    public required ApiEntry Entry { get; init; }

    public required int Environments { get; init; }

    /// <summary>The names of the builds that use it.</summary>
    public required IReadOnlyList<string> Products { get; init; }

    public required FindingUse Use { get; init; }

    /// <summary>Whether the newest builds of the same products still use it.</summary>
    public required NewestState Newest { get; init; }
}

public sealed record ApiList
{
    /// <summary>How many there are in each state. Null when no list of APIs is known.</summary>
    public required IReadOnlyDictionary<ApiState, int>? Counts { get; init; }

    public required IReadOnlyList<ApiSummary> Items { get; init; }

    /// <summary>The different APIs in these builds that the list does not have.</summary>
    public required int NotListed { get; init; }

    /// <summary>The lowest release that somebody runs. Null when nobody said it.</summary>
    public string? LowestRelease { get; init; }
}
