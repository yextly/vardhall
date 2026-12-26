using System.Text.Json.Serialization;

namespace Yextly.Vardhall.Collector.CycloneDx;

internal sealed record Component
{
    public required string Type { get; init; }

    [JsonPropertyName("bom-ref")]
    public required string BomRef { get; init; }

    public string? Group { get; init; }

    public required string Name { get; init; }

    public string? Version { get; init; }

    public IReadOnlyList<Hash>? Hashes { get; init; }

    public string? Purl { get; init; }

    public IReadOnlyList<Property>? Properties { get; init; }
}
