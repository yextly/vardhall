namespace Yextly.Vardhall.Collector.Settings;

/// <summary>One difference between the settings file and the hub.</summary>
internal sealed record HubChange
{
    /// <summary>What changes, for the user.</summary>
    public required string Description { get; init; }

    public required Func<CancellationToken, Task> ApplyAsync { get; init; }
}
