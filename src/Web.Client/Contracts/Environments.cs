namespace Yextly.Vardhall.Web.Client.Contracts;

public sealed record EnvironmentSummary
{
    public required string Name { get; init; }

    public required IReadOnlyList<BuildLink> Applications { get; init; }

    public required int Containers { get; init; }

    /// <summary>Also those without an SBOM.</summary>
    public int Vms { get; init; }

    /// <summary>It is a VM that is in no environment.</summary>
    public bool IsVm { get; init; }

    public required int? Findings { get; init; }

    /// <summary>Its containers, and the applications in them, without an SBOM in the hub.</summary>
    public required int Missing { get; init; }

    /// <summary>The different components that were not checked or not identified. Null when that could not be read.</summary>
    public required int? UncheckedComponents { get; init; }

    /// <summary>How old what is said here can be.</summary>
    public DataAge Age { get; init; } = new(null);

    /// <summary>The worst of what was reported there.</summary>
    public EndState Reports { get; init; }
}

public sealed record EnvironmentDetail
{
    public required string Name { get; init; }

    public required IReadOnlyList<EnvironmentBuild> Applications { get; init; }

    public required IReadOnlyList<EnvironmentBuild> Containers { get; init; }

    /// <summary>What it runs on. Empty when no SBOM of the cluster is known.</summary>
    public IReadOnlyList<EnvironmentBuild> Clusters { get; init; } = [];

    /// <summary>Its servers, and those of its cluster.</summary>
    public IReadOnlyList<VmSummary> Vms { get; init; } = [];

    public required int? Findings { get; init; }

    public required IReadOnlyList<MissingBuild> Missing { get; init; }

    public required IReadOnlyList<BundleMatch> Bundles { get; init; }

    public required int? NotCheckedComponents { get; init; }

    public required int? NotIdentifiedComponents { get; init; }

    /// <summary>How old what is said here can be.</summary>
    public DataAge Age { get; init; } = new(null);

    /// <summary>What was reported there, the first one that ends first. Null when the times are not known.</summary>
    public IReadOnlyList<ReportedItem>? Reports { get; init; }

    /// <summary>The clusters it is on where nobody repeated in time what they share.</summary>
    public IReadOnlyList<string> OldClusters { get; init; } = [];

    /// <summary>The VMs there where nobody repeated in time what runs on them.</summary>
    public IReadOnlyList<string> VmsWithOldReports { get; init; } = [];
}

/// <param name="From">From when everything is that is shown for the environment: the oldest report of something that runs there or in its cluster. Null when that is not known.</param>
public sealed record DataAge(DateTimeOffset? From);

public sealed record EnvironmentBuild
{
    public required BuildLink Build { get; init; }

    public BuildLink? Newest { get; init; }

    /// <summary>Null when they are not known, or the build is not checked any more.</summary>
    public required int? Findings { get; init; }

    public Rating? Worst { get; init; }
}

/// <param name="Bundle">A bundle that lists containers in use here.</param>
/// <param name="Used">How many of its containers are in use here.</param>
/// <param name="Total">How many containers it has.</param>
/// <param name="IsLinked">Whether somebody said that this bundle runs here. Otherwise only its containers do.</param>
public sealed record BundleMatch(BuildLink Bundle, int Used, int Total, bool IsLinked);
