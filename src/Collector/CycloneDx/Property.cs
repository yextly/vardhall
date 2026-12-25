namespace Yextly.Vardhall.Collector.CycloneDx;

internal sealed record Property
{
    public required string Name { get; init; }

    public required string Value { get; init; }
}
