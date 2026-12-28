namespace Yextly.Vardhall.Collector.Connection;

internal sealed record AffectedBuild
{
    /// <summary>Its name, a colon and its version.</summary>
    public required string Build { get; init; }

    public required bool IsContainer { get; init; }

    public bool IsCluster { get; init; }

    /// <summary>Where it runs. For an application, also where its containers do.</summary>
    public required IReadOnlyList<string> Environments { get; init; }

    /// <summary>Whether a bundle delivers it, an obsolete one included.</summary>
    public required bool IsInBundle { get; init; }

    /// <summary>The active bundles that deliver it.</summary>
    public required IReadOnlyList<string> Bundles { get; init; }
}
