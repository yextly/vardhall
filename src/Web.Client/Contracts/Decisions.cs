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

    /// <summary>Attackers use the vulnerability since the risk was accepted, so it is open again.</summary>
    Reopened,

    /// <summary>Somebody decided again since attackers use it. It does not come back when the newer decision ends.</summary>
    Replaced,
}

/// <param name="Vulnerability">The number of the finding.</param>
/// <param name="Component">Together with the number it identifies the finding.</param>
/// <param name="Kind">What is decided.</param>
/// <param name="Scope">For what it counts.</param>
/// <param name="Build">The build, or any build of the product. Null when it counts everywhere.</param>
/// <param name="Reason">Why. For the person who asks later.</param>
/// <param name="EndsOn">The last day, in UTC. An accepted risk needs one.</param>
/// <param name="IsExploited">Whether the page said that attackers use it. The person who decides has to know.</param>
public sealed record DecisionRequest(string? Vulnerability, string? Component, DecisionKind Kind, DecisionScope Scope, Guid? Build, string? Reason, DateOnly? EndsOn, bool IsExploited = false);

/// <summary>The same decision about several vulnerabilities of one component. What attackers use needs a decision of its own.</summary>
/// <param name="Vulnerabilities">Their numbers.</param>
/// <param name="Component">The version of the component that has them.</param>
/// <param name="Kind">What is decided.</param>
/// <param name="Scope">For what it counts.</param>
/// <param name="Build">The build, or any build of the product. Null when it counts everywhere.</param>
/// <param name="Reason">Why. The same for all of them.</param>
/// <param name="EndsOn">The last day, in UTC. An accepted risk needs one.</param>
public sealed record SeveralDecisionsRequest(IReadOnlyList<string>? Vulnerabilities, string? Component, DecisionKind Kind, DecisionScope Scope, Guid? Build, string? Reason, DateOnly? EndsOn)
{
    /// <summary>As many as a page shows at once.</summary>
    public const int Maximum = 1000;
}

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

    /// <summary>Attackers use it since the decision. A decision that still counts needs a new look then.</summary>
    public bool IsFromBeforeAttackers { get; init; }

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
/// <param name="NeedsNewLook">Whether attackers use it since the decision, so somebody should decide again.</param>
/// <param name="IsSetAside">It is not open there, because a rule sets it aside.</param>
public sealed record FindingBuild(BuildLink Build, bool IsDecided, bool IsFalseAlarm = false, bool IsCovered = false, bool NeedsNewLook = false, bool IsSetAside = false);
