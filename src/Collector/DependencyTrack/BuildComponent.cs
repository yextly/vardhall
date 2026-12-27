using System.Text.Json.Nodes;

namespace Yextly.Vardhall.Collector.DependencyTrack;

/// <summary>A component as the SBOM of a build lists it.</summary>
/// <param name="Name">Its name and version.</param>
/// <param name="IsIdentified">False when nothing says which package it is.</param>
/// <param name="IsFile">A single file. The hub looks for no vulnerabilities in it.</param>
/// <param name="Cpe">Its CPE name. Null when there is none.</param>
/// <param name="IsOperatingSystem">Such as Ubuntu in a container.</param>
internal sealed record BuildComponent(ComponentName Name, bool IsIdentified, bool IsFile, string? Cpe = null, bool IsOperatingSystem = false)
{
    public static BuildComponent Parse(JsonNode component)
    {
        var name = ComponentName.Parse(component);
        var kind = DependencyTrackClient.GetText(component, "classifier");
        return new BuildComponent(name, FindingReader.IsIdentified(name, component), kind == "FILE", DependencyTrackClient.GetText(component, "cpe"), kind == "OPERATING_SYSTEM");
    }
}
