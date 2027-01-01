using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.DotNet;
using Yextly.Vardhall.Collector.Images;
using Yextly.Vardhall.Collector.Uploads;

namespace Yextly.Vardhall.Collector.Clusters;

/// <summary>Adds the published names of Kubernetes and containerd to the SBOM that Trivy wrote about a cluster, and marks the parts without one as not identified. Nothing is removed.</summary>
internal static class ClusterBomEnricher
{
    /// <summary>Whether a cluster is what the SBOM describes.</summary>
    public static bool IsCluster(JsonObject bom)
    {
        ArgumentNullException.ThrowIfNull(bom);

        try
        {
            return bom["metadata"]?["component"]?["purl"]?.GetValue<string>().StartsWith(PublishedClusterPart.ClusterType, StringComparison.OrdinalIgnoreCase) == true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            throw new CollectionException($"The SBOM is not valid CycloneDX: {SbomUpload.Show(ex.Message)}", ex);
        }
    }

    /// <summary>Fails when the names are missing, because then an old Kubernetes would look free of vulnerabilities.</summary>
    public static void CheckNames(JsonObject bom)
    {
        ArgumentNullException.ThrowIfNull(bom);

        // Another run changes something exactly when a name or a mark is missing
        var enriched = (JsonObject)bom.DeepClone();
        AddPublishedNames(enriched);
        if (!AreEqual(enriched, bom))
        {
            throw new CollectionException("This SBOM of a cluster has not the names under which vulnerabilities are published. Run \"vardhall enrich\" on it first.");
        }
    }

    private static bool AreEqual(JsonObject first, JsonObject second)
    {
        try
        {
            return JsonNode.DeepEquals(first, second);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            // A text in it is damaged, which .NET notices only when it compares
            throw new CollectionException($"The SBOM is not valid CycloneDX: {SbomUpload.Show(ex.Message)}", ex);
        }
    }

    /// <returns>Null when the SBOM does not describe a cluster.</returns>
    public static ClusterNames? AddPublishedNames(JsonObject bom)
    {
        ArgumentNullException.ThrowIfNull(bom);

        try
        {
            return Add(bom);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            // A value has another type than CycloneDX allows, or is there twice
            throw new CollectionException($"The SBOM is not valid CycloneDX: {SbomUpload.Show(ex.Message)}", ex);
        }
    }

    private static ClusterNames? Add(JsonObject bom)
    {
        if (bom["components"] is not JsonArray components)
        {
            throw new CollectionException("The SBOM has no components.");
        }

        // The cluster itself is the subject, and not in the list
        var all = ImageBomEnricher.Flatten(components).ToList();
        var purls = (bom["metadata"]?["component"] is JsonObject subject ? all.Prepend(subject) : all).Select(x => x["purl"]?.GetValue<string>()).OfType<string>().ToList();

        // In the SBOM of a container, containerd is only a library
        if (!purls.Exists(x => x.StartsWith(PublishedClusterPart.ClusterType, StringComparison.Ordinal)))
        {
            return null;
        }

        var known = purls.ToHashSet(StringComparer.Ordinal);
        var added = new List<string>();
        var notTranslated = new SortedSet<string>(StringComparer.Ordinal);
        var isKubernetesKnown = false;

        foreach (var purl in purls.Where(PublishedClusterPart.IsClusterPart))
        {
            if (PublishedClusterPart.Find(purl) is not { } part)
            {
                notTranslated.Add(purl);
                continue;
            }

            isKubernetesKnown |= purl.StartsWith(PublishedClusterPart.ClusterType, StringComparison.Ordinal);
            if (!known.Add(part.Purl))
            {
                continue;
            }

            components.Add((JsonNode)new JsonObject
            {
                ["type"] = "application",
                ["bom-ref"] = part.Purl,
                ["name"] = part.Name,
                ["version"] = part.Version,
                ["cpe"] = part.Cpe,
                ["purl"] = part.Purl,
                ["properties"] = new JsonArray(new JsonObject { ["name"] = ImageBomEnricher.AliasProperty, ["value"] = purl }),
            });
            added.Add(part.Purl);
        }

        // Read before the others are added, which are not of Kubernetes
        var unknown = string.Join(", ", notTranslated);
        foreach (var component in all.Where(x => IsNotTranslated(x, notTranslated)))
        {
            MarkAsNotIdentified(component);
            notTranslated.Add(component["purl"]?.GetValue<string>() ?? $"{component["name"]?.GetValue<string>()} {component["version"]?.GetValue<string>()}".Trim());
        }

        // Without it, the most important part of the cluster would look free of vulnerabilities
        return isKubernetesKnown
            ? new ClusterNames { Added = added, NotTranslated = [.. notTranslated] }
            : throw new CollectionException($"The version of Kubernetes is not one that vulnerabilities are published for: {SbomUpload.Show(unknown)}. EKS, GKE and OpenShift fix problems without changing it, so they are not supported.");
    }

    // What Trivy writes about a cluster without its content: the system of a node, the images of Kubernetes, and runtimes other than containerd
    private static bool IsNotTranslated(JsonObject component, SortedSet<string> notTranslated) => component["purl"]?.GetValue<string>() is { } purl
        ? notTranslated.Contains(purl) || PublishedClusterPart.IsWithoutVulnerabilities(purl)
        : component["cpe"] == null
            && component["type"]?.GetValue<string>() is var type
            // The group of the parts of a node has no version
            && ((type == "operating-system") || ((type == "application") && !string.IsNullOrEmpty(component["version"]?.GetValue<string>())));

    // The recommended policies report it, so it does not look checked
    private static void MarkAsNotIdentified(JsonObject component)
    {
        if (component["properties"] is not JsonArray properties)
        {
            component["properties"] = properties = [];
        }

        if (!properties.Any(x => x?["name"]?.GetValue<string>() == DotNetCollector.IdentifiedProperty))
        {
            properties.Add((JsonNode)new JsonObject { ["name"] = DotNetCollector.IdentifiedProperty, ["value"] = "false" });
        }
    }
}
