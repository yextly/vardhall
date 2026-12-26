using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Collector.Vulnerabilities;

/// <summary>Where a vulnerability was found, under any of its names.</summary>
internal sealed record AffectedBuilds
{
    /// <summary>All the names the hub knows for it, the one asked for included. Empty when the hub does not know it.</summary>
    public required IReadOnlyList<string> Names { get; init; }

    /// <summary>The active builds that contain it.</summary>
    public required IReadOnlyList<HubProject> Builds { get; init; }

    /// <summary>The bundles that deliver each application in <see cref="Builds"/>, obsolete ones included.</summary>
    public required ILookup<Guid, HubProject> Bundles { get; init; }

    /// <summary>The environment tags of the containers that ship each application in <see cref="Builds"/>. The application itself gets them only at the next "vardhall mark".</summary>
    public required ILookup<Guid, string> ContainerTags { get; init; }

    /// <summary>The obsolete builds that contain it. The hub does not check them any more, so there can be others.</summary>
    public required IReadOnlyList<HubProject> InactiveBuilds { get; init; }
}
