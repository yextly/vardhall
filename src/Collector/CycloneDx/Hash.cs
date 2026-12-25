namespace Yextly.Vardhall.Collector.CycloneDx;

internal sealed record Hash
{
    public required string Alg { get; init; }

    public required string Content { get; init; }
}
