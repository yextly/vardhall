namespace Yextly.Vardhall.Hub.Storage;

/// <summary>A container that an environment runs and the hub has no SBOM for. It has no build that could say where it is in use.</summary>
internal sealed class RunningContainer
{
    public required Guid Id { get; init; }

    /// <summary>In small letters, as in the tags of the builds.</summary>
    public required string Environment { get; init; }

    public required string Name { get; init; }

    public required string Version { get; init; }
}
