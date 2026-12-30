namespace Yextly.Vardhall.Web.Client.Contracts;

/// <summary>Why a plugin could not read a source of its own.</summary>
public sealed record PluginFailure
{
    /// <summary>For people. Empty when the plugin did not say it.</summary>
    public required string Source { get; init; }

    public required PluginFailureKind Kind { get; init; }

    /// <summary>Null when there was no answer.</summary>
    public int? HttpStatus { get; init; }

    public DateTimeOffset? AttemptedAt { get; init; }

    /// <summary>The plugin does not ask before. Null when it asks each time.</summary>
    public DateTimeOffset? NextAttemptAt { get; init; }
}
