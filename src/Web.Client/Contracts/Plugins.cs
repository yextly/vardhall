namespace Yextly.Vardhall.Web.Client.Contracts;

public enum PluginState
{
    Working,

    /// <summary>Its last complete answer is still shown, when there is one.</summary>
    Failed,

    /// <summary>Vardhall asks it for nothing.</summary>
    NotUsed,
}

public enum PluginContent
{
    Builds,
    Findings,
    SupportDates,
    KubernetesApis,

    /// <summary>In which version the makers fixed a vulnerability.</summary>
    Fixes,
}

public sealed record PluginStatus
{
    public required string Name { get; init; }

    /// <summary>What Vardhall takes from it. Empty when that is not known.</summary>
    public required IReadOnlyList<PluginContent> Contents { get; init; }

    public required PluginState State { get; init; }

    /// <summary>Why it is in this state, or what is missing in its answer. Null when there is nothing to say.</summary>
    public string? Reason { get; init; }

    /// <summary>There is a reason, and only administrators get it.</summary>
    public bool IsReasonHidden { get; init; }

    /// <summary>The time of the data that is shown. Null when there is none.</summary>
    public DateTimeOffset? AnsweredAt { get; init; }
}
