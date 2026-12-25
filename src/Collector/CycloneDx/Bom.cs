namespace Yextly.Vardhall.Collector.CycloneDx;

internal sealed record Bom
{
    public string BomFormat { get; init; } = "CycloneDX";

    public string SpecVersion { get; init; } = "1.6";

    public int Version { get; init; } = 1;

    public required Metadata Metadata { get; init; }

    public required IReadOnlyList<Component> Components { get; init; }

    public required IReadOnlyList<Dependency> Dependencies { get; init; }
}
