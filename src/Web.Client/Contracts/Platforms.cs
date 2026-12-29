namespace Yextly.Vardhall.Web.Client.Contracts;

/// <summary>What needs attention is first.</summary>
public enum RetirementState
{
    /// <summary>It does not work any more, at least in the lowest release that somebody runs.</summary>
    Gone,

    /// <summary>The end is known.</summary>
    Leaving,

    /// <summary>No end is announced.</summary>
    Deprecated,
}

/// <summary>Whether the chosen builds name anything of a platform, also what stays.</summary>
public enum PlatformUse
{
    /// <summary>Nothing was found in any build, and not every build could be read.</summary>
    NotKnown,

    /// <summary>No build does.</summary>
    Nowhere,

    /// <summary>Only builds that were not chosen do. One of the chosen builds can still be unread.</summary>
    OnlyInOthers,

    Found,
}

/// <summary>A platform whose plugin is connected, also when the plugin does not answer.</summary>
/// <param name="Id">A part of the address of its page.</param>
/// <param name="Name">For people.</param>
public sealed record PlatformLink(string Id, string Name);

/// <param name="Value">A release, such as 1.25, or a day.</param>
/// <param name="IsDay">Then it is the last day before the change. Otherwise it is the first release with it.</param>
public sealed record MilestoneEntry(string Value, bool IsDay);

/// <summary>A part of a platform that goes away, such as one version of an API of Kubernetes.</summary>
public sealed record RetirementEntry
{
    /// <summary>Such as policy/v1beta1 PodDisruptionBudget.</summary>
    public required string Name { get; init; }

    /// <summary>What finds the components with it.</summary>
    public required string Search { get; init; }

    public required RetirementState State { get; init; }

    /// <summary>Who uses it can still be not affected. It is never gone then.</summary>
    public bool IsOnlyPossible { get; init; }

    public MilestoneEntry? Deprecated { get; init; }

    /// <summary>Null when no end is announced.</summary>
    public MilestoneEntry? Retired { get; init; }

    /// <summary>Such as policy/v1. Null when there is none.</summary>
    public string? Replacement { get; init; }

    public MilestoneEntry? ReplacementSince { get; init; }

    /// <summary>Where to read more. Always https.</summary>
    public string? Link { get; init; }
}

public sealed record RetirementSummary
{
    public required RetirementEntry Entry { get; init; }

    public required int Environments { get; init; }

    /// <summary>The names of the builds that use it.</summary>
    public required IReadOnlyList<ProductLink> Products { get; init; }

    public required FindingUse Use { get; init; }

    /// <summary>Whether the newest builds of the same products still use it.</summary>
    public required NewestState Newest { get; init; }
}

public sealed record RetirementList
{
    /// <summary>The name of the platform.</summary>
    public required string Platform { get; init; }

    /// <summary>How many there are in each state. Null when nothing is known about the platform.</summary>
    public required IReadOnlyDictionary<RetirementState, int>? Counts { get; init; }

    public required IReadOnlyList<RetirementSummary> Items { get; init; }

    /// <summary>Without it, an empty list would look as if everything had been checked.</summary>
    public required PlatformUse Use { get; init; }

    /// <summary>The different parts of the platform in these builds that its plugin says nothing about.</summary>
    public required int NotListed { get; init; }

    /// <summary>The lowest release that somebody runs. Null when it is not known, or the platform has none.</summary>
    public string? LowestRelease { get; init; }

    /// <summary>False when something goes away in a release, and nobody knows which one runs.</summary>
    public required bool IsGoneKnown { get; init; }
}

/// <summary>What one build uses of a platform and goes away.</summary>
public sealed record BuildPlatform(string Name, IReadOnlyList<RetirementEntry> Entries);
