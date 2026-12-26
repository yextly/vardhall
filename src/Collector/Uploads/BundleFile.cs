using System.Text.Json.Nodes;

namespace Yextly.Vardhall.Collector.Uploads;

/// <summary>Checks the files described in docs/wiki/Bundle-SBOMs.md, because Dependency-Track drops what it cannot store without saying so.</summary>
internal static class BundleFile
{
    public const string MarkProperty = "vardhall:bundle";

    public static bool IsBundle(JsonObject bom)
    {
        ArgumentNullException.ThrowIfNull(bom);

        return Read(() => (bom["metadata"]?["properties"] as JsonArray ?? []).Any(x => (GetText(x, "name") == MarkProperty) && (GetText(x, "value") == "true")));
    }

    /// <returns>The containers for which the bundle lists no application.</returns>
    public static IReadOnlyList<string> Check(JsonObject bom)
    {
        ArgumentNullException.ThrowIfNull(bom);

        return Read(() => CheckComponents(bom));
    }

    private static List<string> CheckComponents(JsonObject bom)
    {
        var components = new Dictionary<string, (string Type, string Label)>(StringComparer.Ordinal);
        var labels = new HashSet<(string Type, string Label)>();
        foreach (var component in bom["components"] as JsonArray ?? [])
        {
            var type = GetText(component, "type") ?? throw new CollectionException("A component of the bundle has no type.");
            var name = GetText(component, "name") ?? throw new CollectionException("A component of the bundle has no name.");

            if (component!["components"] is JsonArray { Count: > 0 })
            {
                throw new CollectionException($"{name} has components of its own. The hub would lose where they belong. List them all in \"components\", and link them in \"dependencies\".");
            }

            if (type is not ("container" or "application"))
            {
                continue;
            }

            var version = GetText(component, "version") ?? throw new CollectionException($"{name} has no version.");
            if (type == "container")
            {
#pragma warning disable CA1308
                SbomUpload.CheckContainer(name.ToLowerInvariant(), version);
#pragma warning restore CA1308
            }
            else if ((name.Trim() != name) || (version.Trim() != version))
            {
                throw new CollectionException($"The name and the version of \"{name}:{version}\" cannot start or end with a space.");
            }

            // The hub makes one entry of the two, and can lose the applications of one
            if (!labels.Add((type, $"{name}:{version}".ToUpperInvariant())))
            {
                throw new CollectionException($"The bundle lists {name}:{version} twice.");
            }

            var reference = GetText(component, "bom-ref") ?? throw new CollectionException($"{name} has no \"bom-ref\".");
            if (!components.TryAdd(reference, (type, $"{name}:{version}")))
            {
                throw new CollectionException($"Two components have the \"bom-ref\" {reference}.");
            }
        }

        if (!components.Values.Any(x => x.Type == "container"))
        {
            throw new CollectionException("The bundle lists no container.");
        }

        var delivered = new HashSet<string>(StringComparer.Ordinal);
        var filled = new HashSet<string>(StringComparer.Ordinal);
        foreach (var dependency in bom["dependencies"] as JsonArray ?? [])
        {
            var container = GetText(dependency, "ref") ?? "";
            if (!components.TryGetValue(container, out var found) || (found.Type != "container"))
            {
                continue;
            }

            foreach (var item in dependency!["dependsOn"] as JsonArray ?? [])
            {
                var application = item?.GetValue<string>() ?? "";
                if (!components.TryGetValue(application, out var target) || (target.Type != "application"))
                {
                    throw new CollectionException($"{found.Label} depends on {application}, which is no application of the bundle.");
                }

                delivered.Add(application);
                filled.Add(container);
            }
        }

        return components.FirstOrDefault(x => (x.Value.Type == "application") && !delivered.Contains(x.Key)) is { Key: not null } lost
            ? throw new CollectionException($"No container of the bundle depends on {lost.Value.Label}, so where it runs would not be known.")
            : [.. components.Where(x => (x.Value.Type == "container") && !filled.Contains(x.Key)).Select(x => x.Value.Label)];
    }

    private static T Read<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            throw new CollectionException($"The SBOM is not valid CycloneDX: {ex.Message}", ex);
        }
    }

    private static string? GetText(JsonNode? item, string name)
    {
        var text = (item as JsonObject)?[name]?.GetValue<string>();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }
}
