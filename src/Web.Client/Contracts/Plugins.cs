namespace Yextly.Vardhall.Web.Client.Contracts;

public enum PluginState
{
    Working,

    /// <summary>It answers, but could not read a source of its own the last time. So a part of its data is old or missing.</summary>
    OldData,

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
    Retirements,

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

    /// <summary>Why its own sources could not be read. Only administrators get it.</summary>
    public IReadOnlyList<PluginFailure> Failures { get; init; } = [];

    /// <summary>It gave no complete answer that makes sense, and no cause. Only administrators get it.</summary>
    public bool IsAnswerMissing { get; init; }

    /// <summary>Vardhall itself decided not to use a part of what it has from the plugin, and the reason says why. Only administrators get it.</summary>
    public bool IsAnswerRefused { get; init; }

    /// <summary>Null when it never said it. Only administrators get it.</summary>
    public string? Id { get; init; }

    /// <summary>The name of its container in the log of Vardhall, with its place in the settings. Only administrators get it.</summary>
    public string? Container { get; init; }

    /// <summary>The time of the data that is shown. Null when there is none.</summary>
    public DateTimeOffset? AnsweredAt { get; init; }

    /// <summary>For everybody who is not an administrator. It names what they may see, so something new stays hidden until somebody adds it here.</summary>
    public PluginStatus WithoutCause() => new() { Name = Name, Contents = Contents, State = State, IsReasonHidden = Reason != null, AnsweredAt = AnsweredAt };
}
