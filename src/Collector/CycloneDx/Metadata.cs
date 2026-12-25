namespace Yextly.Vardhall.Collector.CycloneDx;

internal sealed record Metadata
{
    public required Component Component { get; init; }
}
