using System.Text.Json.Serialization;

namespace Yextly.Vardhall.Collector.CycloneDx;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = true,
    NewLine = "\n")]
[JsonSerializable(typeof(Bom))]
internal sealed partial class BomJsonContext : JsonSerializerContext;
