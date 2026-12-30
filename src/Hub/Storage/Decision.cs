using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Storage;

/// <summary>What a person decided about one vulnerability in one version of a component. It is never deleted, so the reason stays.</summary>
internal sealed class Decision
{
    public const int MaximumReason = 1000;

    public required Guid Id { get; init; }

    /// <summary>The number that the finding had then.</summary>
    public required string Vulnerability { get; init; }

    public required string Component { get; init; }

    public required DecisionKind Kind { get; init; }

    public required DecisionScope Scope { get; init; }

    /// <summary>The name of the application, container, cluster or VM. Null when it counts everywhere.</summary>
    /// <remarks>By name and not by the id of the plugin, because another inventory has other ids.</remarks>
    public string? Product { get; init; }

    public bool IsContainer { get; init; }

    public bool IsCluster { get; init; }

    public bool IsVm { get; init; }

    /// <summary>Only for a decision about one build.</summary>
    public string? Version { get; init; }

    public required string Reason { get; init; }

    /// <summary>The last day on which it counts, in UTC.</summary>
    public DateOnly? EndsOn { get; init; }

    /// <summary>Whether attackers already used it then. False also when nobody said so, and for the decisions from before this was kept.</summary>
    public bool WasExploited { get; init; }

    /// <summary>When Vardhall first saw that attackers use it, after the decision. Null when it never did, and when the person knew it.</summary>
    public DateTimeOffset? AttackedAt { get; set; }

    public required string MadeBy { get; init; }

    public required DateTimeOffset MadeAt { get; init; }

    public string? UndoneBy { get; set; }

    public DateTimeOffset? UndoneAt { get; set; }
}
