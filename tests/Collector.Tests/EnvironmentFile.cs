using System.Text;
using System.Text.Json.Nodes;

namespace Yextly.Vardhall.Collector.Tests;

/// <summary>Builds environment SBOMs with invented names.</summary>
internal static class EnvironmentFile
{
    public const string Shop = "registry.example.com/web/shop";
    public const string Ingress = "registry.example.com/base/ingress";

    public static readonly DateTimeOffset Now = new(2026, 1, 31, 22, 0, 0, TimeSpan.Zero);

    public static JsonObject Create(string name, string? cluster, params (string Name, string Version)[] containers)
    {
        var properties = new JsonArray(Property("vardhall:environment:kind", cluster == null ? "cluster" : "environment"));
        if (cluster != null)
        {
            properties.Add((JsonNode)Property("vardhall:environment:cluster", cluster));
        }

        return new JsonObject
        {
            ["bomFormat"] = "CycloneDX",
            ["specVersion"] = "1.6",
            ["version"] = 1,
            ["metadata"] = new JsonObject
            {
                ["timestamp"] = "2026-01-31T22:00:00Z",
                ["component"] = new JsonObject { ["type"] = "platform", ["bom-ref"] = "environment", ["name"] = name },
                ["properties"] = properties,
            },
            ["components"] = new JsonArray([.. containers.Select(x => new JsonObject
            {
                ["type"] = "container",
                ["bom-ref"] = $"{x.Name}:{x.Version}",
                ["name"] = x.Name,
                ["version"] = x.Version,
            })]),
            ["compositions"] = new JsonArray(new JsonObject { ["aggregate"] = "complete", ["assemblies"] = new JsonArray("environment") }),
        };
    }

    public static JsonObject Property(string name, string value) => new() { ["name"] = name, ["value"] = value };

    public static byte[] ToBytes(this JsonObject bom) => Encoding.UTF8.GetBytes(bom.ToJsonString());
}
