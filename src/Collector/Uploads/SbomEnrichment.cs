using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.Clusters;
using Yextly.Vardhall.Collector.Images;

namespace Yextly.Vardhall.Collector.Uploads;

/// <summary>What an SBOM needed, so that its components are found under the names that vulnerabilities are published for.</summary>
internal sealed record SbomEnrichment
{
    public required IReadOnlyList<string> RuntimeNames { get; init; }

    public required IReadOnlyList<SourcePackageName> SourcePackages { get; init; }

    public required SnapPackages Snaps { get; init; }

    /// <summary>The components that lost a package URL that cannot be right.</summary>
    public required IReadOnlyList<string> Unidentified { get; init; }

    /// <summary>The versions of the kernels that were described twice, and how many entries were removed.</summary>
    public required (IReadOnlyList<string> Versions, int Count) Kernels { get; init; }

    /// <summary>Null when the SBOM does not describe a cluster.</summary>
    public required ClusterNames? Cluster { get; init; }

    /// <summary>False only when the SBOM is certainly still the same. In a cluster, a part can get a mark without a new name.</summary>
    public bool CanHaveChanged => (RuntimeNames.Count > 0) || (SourcePackages.Count > 0) || (Snaps.Completed.Count > 0) || (Unidentified.Count > 0) || (Kernels.Count > 0) || (Cluster != null);

    /// <summary>Changes the SBOM. A second time changes nothing.</summary>
    /// <param name="bom">The SBOM.</param>
    /// <param name="root">The folder with the files that the SBOM describes, such as "/". Null when they are not here.</param>
    /// <param name="day">The day that decides which releases of Ubuntu are supported. Null for today.</param>
    public static SbomEnrichment Apply(JsonObject bom, DirectoryInfo? root = null, DateOnly? day = null)
    {
        var today = day ?? DateOnly.FromDateTime(DateTime.UtcNow);
        // The order of the added components in the file
        var kernels = ImageBomEnricher.RemoveRepeatedKernels(bom, today);
        var unidentified = ImageBomEnricher.RemoveUnusableNames(bom);
        var runtimeNames = ImageBomEnricher.AddRuntimeNames(bom);
        // Only the SBOM about a cluster. Another one can name a part of it, and is not about its version
        var cluster = ClusterBomEnricher.IsCluster(bom) ? ClusterBomEnricher.AddPublishedNames(bom) : null;
        var snaps = ImageBomEnricher.AddSnapReleases(bom, root, today);
        var sourcePackages = ImageBomEnricher.AddSourcePackages(bom);

        return new SbomEnrichment { RuntimeNames = runtimeNames, SourcePackages = sourcePackages, Snaps = snaps, Unidentified = unidentified, Kernels = kernels, Cluster = cluster };
    }

    /// <summary>One message for each line. None when there is nothing to say.</summary>
    public IEnumerable<string> Describe()
    {
        if (RuntimeNames.Count > 0)
        {
            yield return $"{RuntimeNames.Count} runtime names added";
            foreach (var purl in RuntimeNames)
            {
                yield return $"Added: {purl}";
            }
        }

        if (Unidentified.Count > 0)
        {
            yield return $"{Unidentified.Count} components are not identified, because their name cannot be the one of a NuGet package, or is too long for Dependency-Track";
        }

        if (Cluster != null)
        {
            yield return $"{Cluster.Added.Count} names of the cluster added";
            foreach (var purl in Cluster.Added)
            {
                yield return $"Added: {purl}";
            }

            foreach (var purl in Cluster.NotTranslated)
            {
                yield return $"Not translated, so nothing is found for it: {purl}";
            }
        }

        if (Kernels.Count > 0)
        {
            yield return $"{Kernels.Count} entries of the kernel left out, because the packages of Ubuntu describe it too: {string.Join(", ", Kernels.Versions)}";
        }

        if (Snaps.Completed.Count > 0)
        {
            yield return $"{Snaps.Completed.Count} Ubuntu packages inside snaps got their release";
        }

        if (Snaps.Unknown.Count > 0)
        {
            yield return $"The Ubuntu release inside these snaps is not known, so problems that were fixed long ago are reported for them: {string.Join(", ", Snaps.Unknown)}. {(Snaps.HasFiles ? "Their files do not say it, or cannot be read" : "Run \"vardhall enrich\" on the server, with --root /")}";
        }

        if (Snaps.Old.Count > 0)
        {
            yield return $"These snaps have packages of an Ubuntu release out of standard support, so problems that were fixed long ago are reported for them: {string.Join(", ", Snaps.Old)}";
        }

        if (SourcePackages.Count > 0)
        {
            yield return $"{SourcePackages.Count} source packages added";
            yield return $"Problems in them are found only with the data of: {string.Join(", ", SourcePackages.Select(x => x.Release ?? x.Distribution).Distinct().Order(StringComparer.Ordinal))}";
        }
    }
}
