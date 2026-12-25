namespace Yextly.Vardhall.Collector.Hub;

/// <summary>A build stored in Dependency-Track.</summary>
internal sealed record HubProject
{
    public required Guid Uuid { get; init; }

    public required string Name { get; init; }

    public string? Version { get; init; }

    public required bool IsContainer { get; init; }

    public required bool IsLatest { get; init; }

    public required bool IsActive { get; init; }

    public required IReadOnlyList<string> Tags { get; init; }

    public override string ToString() => $"{Name}:{Version}";
}
