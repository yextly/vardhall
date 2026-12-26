namespace Yextly.Vardhall.Collector.Connection;

/// <summary>What the hub changed, and what needs attention. A build is written as its name, a colon and its version.</summary>
internal sealed record MarkResult
{
    /// <summary>What changed, or would change in a dry run.</summary>
    public required IReadOnlyList<MarkedBuild> Changes { get; init; }

    /// <summary>How many builds had to change.</summary>
    public required int Planned { get; init; }

    /// <summary>What could not be changed, and why. In the order in which it happened.</summary>
    public required IReadOnlyList<string> Failures { get; init; }

    /// <summary>Why what is in use is not fully known. When there is one, no build becomes inactive.</summary>
    public required IReadOnlyList<string> Problems { get; init; }

    /// <summary>Environments to remove that the hub does not know.</summary>
    public required IReadOnlyList<string> AlreadyRemoved { get; init; }

    /// <summary>Containers in use without an SBOM.</summary>
    public required IReadOnlyList<string> Unknown { get; init; }

    /// <summary>Applications without an SBOM, inside a container in use.</summary>
    public required IReadOnlyList<UnknownApplication> UnknownApplications { get; init; }

    /// <summary>Containers whose applications no bundle tells.</summary>
    public required IReadOnlyList<string> Unlinked { get; init; }

    /// <summary>Entries for which no SBOM was ever imported.</summary>
    public required IReadOnlyList<string> Empty { get; init; }
}
