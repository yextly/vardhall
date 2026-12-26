using Yextly.Vardhall.Collector.Hub;

namespace Yextly.Vardhall.Collector.Vulnerabilities;

/// <summary>Where a vulnerability was found, under any of its names.</summary>
internal sealed record AffectedBuilds
{
    /// <summary>All the names the hub knows for it, the one asked for included. Empty when the hub does not know it.</summary>
    public required IReadOnlyList<string> Names { get; init; }

    /// <summary>The active builds that contain it.</summary>
    public required IReadOnlyList<HubProject> Builds { get; init; }

    /// <summary>The obsolete builds that contain it. The hub does not check them any more, so there can be others.</summary>
    public required IReadOnlyList<HubProject> InactiveBuilds { get; init; }
}
