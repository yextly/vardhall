namespace Yextly.Vardhall.Collector.Settings;

/// <summary>A rule that reports components in the hub.</summary>
internal sealed record HubPolicy
{
    public required string Name { get; init; }

    /// <summary>How serious it is: INFO, WARN or FAIL.</summary>
    public required string State { get; init; }

    /// <summary>The condition, in the expression language of Dependency-Track.</summary>
    public required string Expression { get; init; }
}
