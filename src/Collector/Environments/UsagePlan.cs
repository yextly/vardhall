namespace Yextly.Vardhall.Collector.Environments;

internal sealed record UsagePlan
{
    /// <summary>In the order to apply them. Builds that become inactive come last, so a run that stops halfway leaves too many builds active, never too few.</summary>
    public required IReadOnlyList<ProjectChange> Changes { get; init; }

    /// <summary>Why what is in use is not fully known. When there is one, no build becomes inactive.</summary>
    public required IReadOnlyList<string> Problems { get; init; }

    /// <summary>Environments to remove that the hub does not know, for example because an earlier run removed them.</summary>
    public required IReadOnlyList<string> AlreadyRemoved { get; init; }

    /// <summary>Containers in use that the hub does not have, so nobody checks them.</summary>
    public required IReadOnlyList<ContainerReference> Unknown { get; init; }
}
