namespace Yextly.Vardhall.Collector.Clusters;

/// <summary>What was done to the SBOM of a cluster.</summary>
internal sealed record ClusterNames
{
    /// <summary>The package URLs that were added.</summary>
    public required IReadOnlyList<string> Added { get; init; }

    /// <summary>The parts of the cluster for which no published name is known. Nothing is found for them, which does not mean that they are safe.</summary>
    public required IReadOnlyList<string> NotTranslated { get; init; }
}
