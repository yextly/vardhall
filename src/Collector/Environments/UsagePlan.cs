using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Collector.Environments;

internal sealed record UsagePlan
{
    /// <summary>In the order to apply them. Builds that become inactive come last, so a run that stops halfway leaves too many builds active, never too few.</summary>
    public required IReadOnlyList<ProjectChange> Changes { get; init; }

    /// <summary>Why what is in use is not fully known. When there is one, no build becomes inactive.</summary>
    public required IReadOnlyList<string> Problems { get; init; }

    /// <summary>Environments to remove that the hub does not know, for example because an earlier run removed them.</summary>
    public required IReadOnlyList<string> AlreadyRemoved { get; init; }

    /// <summary>Containers in use that the hub does not have, so nobody checks them.</summary>
    public required IReadOnlyList<ContainerReference> Unknown { get; init; }

    /// <summary>The same for each environment, with what its cluster shares.</summary>
    public required IReadOnlyList<UncheckedContainer> UnknownByEnvironment { get; init; }

    /// <summary>The environments for which that is all there is. In the others, what ran before may still run. In small letters.</summary>
    public required IReadOnlyList<string> FullyKnown { get; init; }

    /// <summary>Applications inside a container in use that have no SBOM in the hub, so nobody checks them.</summary>
    public required IReadOnlyList<(ApplicationReference Application, ContainerReference Container)> UnknownApplications { get; init; }

    /// <summary>Containers in use, or the newest of their line, whose applications no bundle tells, although the bundles tell those of others like them. When there is one, no application becomes inactive.</summary>
    public required IReadOnlyList<ContainerReference> Unlinked { get; init; }

    /// <summary>Entries without an SBOM. Each one can be a bundle that is missing, so no application becomes inactive.</summary>
    public required IReadOnlyList<HubProject> Empty { get; init; }
}
