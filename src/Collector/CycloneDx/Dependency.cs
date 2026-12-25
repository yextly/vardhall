namespace Yextly.Vardhall.Collector.CycloneDx;

internal sealed record Dependency
{
    public required string Ref { get; init; }

    public required IReadOnlyList<string> DependsOn { get; init; }
}
