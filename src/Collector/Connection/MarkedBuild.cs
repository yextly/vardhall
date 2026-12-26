namespace Yextly.Vardhall.Collector.Connection;

internal sealed record MarkedBuild
{
    public required string Build { get; init; }

    public required bool IsActive { get; init; }

    /// <summary>All the environments that are recorded for it now.</summary>
    public required IReadOnlyList<string> Environments { get; init; }
}
