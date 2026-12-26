using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Web.Reading;

/// <summary>A component in one version. The same one in two builds is equal.</summary>
internal sealed record ComponentName
{
    public required string Name { get; init; }

    public required string Version { get; init; }

    /// <summary>Without its qualifiers, such as the processor.</summary>
    public string? Purl { get; init; }

    public string Key => Purl ?? $"{Name} {Version}".TrimEnd();

    /// <summary>Such as nuget.</summary>
    public string? Type => Purl is { } purl && (purl.IndexOf('/', StringComparison.Ordinal) is var end and > 4) ? purl[4..end] : null;

    public static ComponentName Parse(JsonNode? component)
    {
        var name = DependencyTrackClient.GetText(component, "name") ?? throw new HubException("A component has no name. Is this Dependency-Track 5?");
        var group = DependencyTrackClient.GetText(component, "group");
        var purl = DependencyTrackClient.GetText(component, "purl");

        return new ComponentName
        {
            Name = string.IsNullOrEmpty(group) ? name : $"{group}/{name}",
            Version = DependencyTrackClient.GetText(component, "version") ?? "",
            Purl = string.IsNullOrEmpty(purl) ? null : purl.Split('?', '#')[0],
        };
    }
}
