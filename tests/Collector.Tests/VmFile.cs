using System.Text.Json.Nodes;

namespace Yextly.Vardhall.Collector.Tests;

/// <summary>What Syft writes about a server.</summary>
internal static class VmFile
{
    public const string Time = "2026-01-01T10:00:00Z";

    public static string Create(string type = "file", string? time = Time, string release = "24.04", params string[] packages) => new JsonObject
    {
        ["bomFormat"] = "CycloneDX",
        ["specVersion"] = "1.6",
        ["metadata"] = new JsonObject
        {
            ["timestamp"] = time,
            ["component"] = new JsonObject { ["type"] = type, ["bom-ref"] = "root", ["name"] = "/" },
        },
        ["components"] = new JsonArray(
        [
            new JsonObject { ["type"] = "operating-system", ["bom-ref"] = "os", ["name"] = "ubuntu", ["version"] = release },
            .. (packages is [] ? ["openssl"] : packages).Select(x => new JsonObject { ["type"] = "library", ["bom-ref"] = x, ["name"] = x, ["version"] = "3.0.13-0ubuntu3", ["purl"] = $"pkg:deb/ubuntu/{x}@3.0.13-0ubuntu3?arch=amd64&distro=ubuntu-{release}" }),
        ]),
    }.ToJsonString();
}
