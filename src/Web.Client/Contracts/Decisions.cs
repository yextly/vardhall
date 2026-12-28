namespace Yextly.Vardhall.Web.Client.Contracts;

public enum DecisionKind
{
    /// <summary>The vulnerability cannot be used here.</summary>
    NotAffected,

    /// <summary>It can, and somebody takes responsibility for that until a day.</summary>
    RiskAccepted,
}

public enum DecisionScope
{
    /// <summary>One version of an application or a container.</summary>
    Build,

    /// <summary>All versions of it, the later ones included.</summary>
    Product,
    Everywhere,
}

public enum DecisionState
{
    Active,

    /// <summary>Its last day has passed, so the finding is open again.</summary>
    Ended,
    Undone,
}

/// <param name="Vulnerability">The number of the finding.</param>
/// <param name="Component">Together with the number it identifies the finding.</param>
/// <param name="Kind">What is decided.</param>
/// <param name="Scope">For what it counts.</param>
/// <param name="Build">The build, or any build of the product. Null when it counts everywhere.</param>
/// <param name="Reason">Why. For the person who asks later.</param>
/// <param name="EndsOn">The last day, in UTC. An accepted risk needs one.</param>
public sealed record DecisionRequest(string? Vulnerability, string? Component, DecisionKind Kind, DecisionScope Scope, Guid? Build, string? Reason, DateOnly? EndsOn);

public sealed record DecisionInfo
{
    public required Guid Id { get; init; }

    public required DecisionKind Kind { get; init; }

    public required DecisionScope Scope { get; init; }

    public required DecisionState State { get; init; }

    /// <summary>The name of the application or container. Null when it counts everywhere.</summary>
    public string? Product { get; init; }

    /// <summary>Only for a decision about one build.</summary>
    public string? Version { get; init; }

    public required string Reason { get; init; }

    public DateOnly? EndsOn { get; init; }

    public required string MadeBy { get; init; }

    public required DateTimeOffset MadeAt { get; init; }

    public string? UndoneBy { get; init; }

    public DateTimeOffset? UndoneAt { get; init; }
}

/// <param name="Kind">What was decided.</param>
/// <param name="EndsOn">The last day. Null when it has no end.</param>
public sealed record DecisionMark(DecisionKind Kind, DateOnly? EndsOn);

/// <param name="Build">A build that has the finding.</param>
/// <param name="IsDecided">Whether a decision counts for it.</param>
/// <param name="IsFalseAlarm">It is not open there, because a maker proves that it is wrong.</param>
/// <param name="IsCovered">It is not open there, because an exception covers it everywhere the build is used.</param>
public sealed record FindingBuild(BuildLink Build, bool IsDecided, bool IsFalseAlarm = false, bool IsCovered = false);
