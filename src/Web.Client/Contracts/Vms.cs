namespace Yextly.Vardhall.Web.Client.Contracts;

/// <summary>A server, virtual or physical, in a list.</summary>
public sealed record VmSummary
{
    /// <summary>Without an id when somebody linked it and the hub has no SBOM.</summary>
    public required BuildLink Build { get; init; }

    /// <summary>Where it is, also through its cluster.</summary>
    public required IReadOnlyList<string> Environments { get; init; }

    /// <summary>Null when it is not known.</summary>
    public VmSystem? System { get; init; }

    /// <summary>Its different open and urgent vulnerabilities. Null when they are not known, or it is not checked any more.</summary>
    public int? Urgent { get; init; }

    /// <summary>From when its SBOM is. Null without one.</summary>
    public DateTimeOffset? SbomFrom { get; init; }

    /// <summary>The SBOM is so old that nobody knows what is installed now.</summary>
    public bool IsOld { get; init; }

    /// <summary>Somebody linked something to it, so there is a page about that also without an SBOM.</summary>
    public bool RunsSomething { get; init; }
}

/// <summary>The operating system of a VM.</summary>
/// <param name="Name">As the support dates write it, or the SBOM when they do not know it.</param>
/// <param name="Version">Empty when the SBOM has none.</param>
/// <param name="State">Whether it still gets security fixes.</param>
/// <param name="LastDay">The last day with them, when it is known.</param>
public sealed record VmSystem(string Name, string Version, SupportState State, DateOnly? LastDay);

/// <summary>What only the page of a VM shows.</summary>
public sealed record VmDetail
{
    /// <summary>Null when the SBOM names none.</summary>
    public VmSystem? System { get; init; }

    /// <summary>From when the SBOM is. The upload can be later.</summary>
    public DateTimeOffset? SbomFrom { get; init; }

    /// <summary>The SBOM is so old that nobody knows what is installed now.</summary>
    public bool IsOld { get; init; }

    /// <summary>How many different components an earlier SBOM had, when this one has far fewer. Null when it does not.</summary>
    public int? ComponentsBefore { get; init; }

    /// <summary>How many this one had when it was uploaded.</summary>
    public int Components { get; init; }

    public required IReadOnlyList<EnvironmentBuild> Applications { get; init; }

    public required IReadOnlyList<EnvironmentBuild> Containers { get; init; }

    public required IReadOnlyList<BuildLink> Bundles { get; init; }

    /// <summary>What runs on it without an SBOM.</summary>
    public required IReadOnlyList<MissingBuild> Missing { get; init; }

    /// <summary>What was reported to run on it, the first one that ends first. Null when the times are not known.</summary>
    public required IReadOnlyList<ReportedItem>? Reports { get; init; }
}
