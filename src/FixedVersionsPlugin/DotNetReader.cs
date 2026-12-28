using System.Text.Json;
using System.Text.Json.Serialization;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.FixedVersionsPlugin;

/// <summary>Reads the list of releases that Microsoft publishes for one version of .NET. It says which vulnerabilities each of them fixed.</summary>
internal static partial class DotNetReader
{
    /// <exception cref="FormatException">It is not such a list.</exception>
    public static IReadOnlyList<PackageFixes> Read(byte[] file)
    {
        Channel? channel;
        try
        {
            channel = JsonSerializer.Deserialize(file, SourceContext.Default.Channel);
        }
        catch (JsonException ex)
        {
            throw new FormatException("It is no list of releases.", ex);
        }

        if (channel is not { Version.Length: > 0, Releases.Count: > 0 })
        {
            throw new FormatException("There is no release in it.");
        }

        // The list does not say which part had the vulnerability, so both of them have the fix
        var release = $"dotnet-{channel.Version}";
        var runtime = new PackageFixes { Release = release, Name = "Microsoft.NETCore.App" };
        var web = new PackageFixes { Release = release, Name = "Microsoft.AspNetCore.App" };
        foreach (var item in channel.Releases)
        {
            Add(runtime, item, item.Runtime);
            Add(web, item, item.Web);
        }

        return [runtime, web];
    }

    private static void Add(PackageFixes package, Release release, Part? part)
    {
        // Some releases have only a new SDK
        if (part?.Version is { Length: > 0 } version)
        {
            package.Fixes.AddRange((release.Vulnerabilities ?? []).Select(x => x.Number).OfType<string>().Distinct().Select(x => new Fix { Number = x, Version = version, Link = release.Notes ?? "" }));
        }
    }

    internal sealed record Channel([property: JsonPropertyName("channel-version")] string? Version, [property: JsonPropertyName("releases")] IReadOnlyList<Release>? Releases);

    internal sealed record Release(
        [property: JsonPropertyName("cve-list")] IReadOnlyList<Entry>? Vulnerabilities,
        [property: JsonPropertyName("release-notes")] string? Notes,
        [property: JsonPropertyName("runtime")] Part? Runtime,
        [property: JsonPropertyName("aspnetcore-runtime")] Part? Web);

    internal sealed record Entry([property: JsonPropertyName("cve-id")] string? Number);

    internal sealed record Part([property: JsonPropertyName("version")] string? Version);

    [JsonSerializable(typeof(Channel))]
    private sealed partial class SourceContext : JsonSerializerContext;
}
