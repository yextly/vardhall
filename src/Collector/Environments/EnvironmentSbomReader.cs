using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Yextly.Vardhall.Collector.Environments;

/// <summary>Reads the files described in docs/wiki/Environment-SBOMs.md.</summary>
internal static class EnvironmentSbomReader
{
    private const string KindProperty = "vardhall:environment:kind";
    private const string ClusterProperty = "vardhall:environment:cluster";
    private const string GapProperty = "vardhall:gap";

    /// <summary>Reads every JSON file of a folder. One bad file fails them all, because the rest is not the whole picture.</summary>
    public static IReadOnlyList<EnvironmentSbom> ReadFolder(DirectoryInfo folder)
    {
        ArgumentNullException.ThrowIfNull(folder);

        if (!folder.Exists)
        {
            throw new CollectionException($"The folder {folder.FullName} does not exist.");
        }

        var result = new Dictionary<string, EnvironmentSbom>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in folder.EnumerateFiles("*.json", SearchOption.AllDirectories).OrderBy(x => x.FullName, StringComparer.Ordinal))
        {
            EnvironmentSbom environment;
            try
            {
                environment = Read(File.ReadAllBytes(file.FullName));
            }
            catch (CollectionException ex)
            {
                throw new CollectionException($"{Path.GetRelativePath(folder.FullName, file.FullName)}: {ex.Message}", ex);
            }

            if (!result.TryAdd(environment.Name, environment))
            {
                throw new CollectionException($"Two files describe the environment {environment.Name}.");
            }
        }

        return result.Count > 0 ? [.. result.Values] : throw new CollectionException($"The folder {folder.FullName} has no environment SBOM.");
    }

    public static EnvironmentSbom Read(byte[] content)
    {
        try
        {
            if ((JsonNode.Parse(content) is JsonObject bom) && (GetText(bom, "bomFormat") == "CycloneDX"))
            {
                return Read(bom);
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new CollectionException($"The file cannot be read: {ex.Message}", ex);
        }

        throw new CollectionException("The file is not a CycloneDX SBOM in JSON.");
    }

    private static EnvironmentSbom Read(JsonObject bom)
    {
        var metadata = bom["metadata"] as JsonObject ?? throw new CollectionException("The SBOM has no metadata.");
        var name = GetText(metadata["component"] as JsonObject, "name") ?? throw new CollectionException("The environment has no name.");

        if (!DateTimeOffset.TryParse(GetText(metadata, "timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var timestamp))
        {
            throw new CollectionException("The SBOM does not say when it was made.");
        }

        var properties = (metadata["properties"] as JsonArray ?? []).OfType<JsonObject>().ToLookup(x => GetText(x, "name"), x => GetText(x, "value"));
        if (properties[KindProperty].SingleOrDefault() is not ("environment" or "cluster"))
        {
            throw new CollectionException($"The property {KindProperty} has to be \"environment\" or \"cluster\".");
        }

        var isCluster = properties[KindProperty].Single() == "cluster";
        var aggregates = (bom["compositions"] as JsonArray ?? []).OfType<JsonObject>().Select(x => GetText(x, "aggregate")).ToList();

        return new EnvironmentSbom
        {
            Name = name,
            Cluster = isCluster ? null : properties[ClusterProperty].SingleOrDefault(),
            Timestamp = timestamp,
            // Only a clear statement counts. Everything else means that something can be missing
            IsComplete = (aggregates.Count > 0) && aggregates.All(x => x == "complete") && !properties[GapProperty].Any(),
            Containers = ReadContainers(bom),
        };
    }

    private static HashSet<ContainerReference> ReadContainers(JsonObject bom)
    {
        var components = bom["components"] as JsonArray ?? throw new CollectionException("The SBOM has no components.");

        return [.. components.OfType<JsonObject>().Where(x => GetText(x, "type") == "container").Select(x => new ContainerReference
        {
            Name = GetText(x, "name") ?? throw new CollectionException("A container has no name."),
            Version = GetText(x, "version") ?? throw new CollectionException($"The container {GetText(x, "name")} has no version."),
        })];
    }

    private static string? GetText(JsonObject? item, string name)
    {
        var text = item?[name]?.GetValue<string>();
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }
}
