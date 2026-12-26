using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.Images;

namespace Yextly.Vardhall.Collector.Clusters;

/// <summary>Adds the published names of Kubernetes and containerd to the SBOM that Trivy wrote about a cluster. Nothing is changed or removed.</summary>
internal static class ClusterBomCompleter
{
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
            throw new CollectionException($"The SBOM is not valid CycloneDX: {ex.Message}", ex);
        }
    }

    private static ClusterNames? Add(JsonObject bom)
    {
        if (bom["components"] is not JsonArray components)
        {
            throw new CollectionException("The SBOM has no components.");
        }

        // The cluster itself is the subject, and not in the list
        var all = ImageBomCompleter.Flatten(components).ToList();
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
                ["properties"] = new JsonArray(new JsonObject { ["name"] = ImageBomCompleter.AliasProperty, ["value"] = purl }),
            });
            added.Add(part.Purl);
        }

        // Without it, the most important part of the cluster would look free of vulnerabilities
        return isKubernetesKnown
            ? new ClusterNames { Added = added, NotTranslated = [.. notTranslated] }
            : throw new CollectionException($"The version of Kubernetes is not one that vulnerabilities are published for: {string.Join(", ", notTranslated)}. EKS, GKE and OpenShift fix problems without changing it, so they are not supported.");
    }
}
