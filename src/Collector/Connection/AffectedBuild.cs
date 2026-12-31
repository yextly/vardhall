namespace Yextly.Vardhall.Collector.Connection;

internal sealed record AffectedBuild
{
    /// <summary>Its name, a colon and its version. For a VM only its name.</summary>
    public required string Build { get; init; }

    public required bool IsContainer { get; init; }

    public bool IsCluster { get; init; }

    public bool IsVm { get; init; }

    /// <summary>Where it runs. For an application, also where its containers do.</summary>
    public required IReadOnlyList<string> Environments { get; init; }

    /// <summary>Whether a known container ships it, an obsolete one included.</summary>
    public required bool IsShipped { get; init; }

    /// <summary>The active bundles that deliver it.</summary>
    public required IReadOnlyList<string> Bundles { get; init; }
}
