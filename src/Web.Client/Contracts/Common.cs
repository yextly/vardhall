namespace Yextly.Vardhall.Web.Client.Contracts;

/// <summary>Has causes that only administrators get.</summary>
public interface IExplained
{
    /// <summary>The same for everybody else.</summary>
    object WithoutCauses();
}

/// <summary>What a page shows, with how far it can be trusted.</summary>
public sealed record Answer<T> : IExplained
{
    /// <summary>When the hub was read. The host keeps a reading for a short time.</summary>
    public required DateTimeOffset ReadAt { get; init; }

    /// <summary>What could not be read. The figures that depend on it are null.</summary>
    public required IReadOnlyList<string> Problems { get; init; }

    /// <summary>Why it could not be read, only for administrators. They name plugins and their sources.</summary>
    public IReadOnlyList<string> Details { get; init; } = [];

    public required T Content { get; init; }

    public object WithoutCauses() => this with { Details = [] };
}

public enum BuildKind
{
    Application,
    Container,
    Bundle,
    Cluster,
    Vm,
}

public enum Severity
{
    Unassigned,
    Info,
    Low,
    Medium,
    High,
    Critical,
}

/// <param name="Severity">How bad it is, as the hub says.</param>
/// <param name="Score">The CVSS score. Null when the hub has none.</param>
public sealed record Rating(Severity Severity, double? Score);

/// <summary>One version of something that is delivered.</summary>
public sealed record BuildLink
{
    /// <summary>Null when the hub has no SBOM for it, so nothing about it was checked.</summary>
    public Guid? Id { get; init; }

    public required BuildKind Kind { get; init; }

    public required string Name { get; init; }

    public required string Version { get; init; }

    /// <summary>The hub does not check an inactive build any more.</summary>
    public bool IsActive { get; init; }

    /// <summary>The name without the registry and the folders.</summary>
    public string ShortName => Kind == BuildKind.Container ? Name[(Name.LastIndexOf('/') + 1)..] : Name;
}

/// <summary>A product, where only its name is shown.</summary>
/// <param name="Name">Without the registry and the folders.</param>
/// <param name="Build">The build of it to open.</param>
/// <param name="Version">The version of that build.</param>
public sealed record ProductLink(string Name, Guid Build, string Version)
{
    /// <summary>A VM and an application can have the same name.</summary>
    public bool IsVm { get; init; }
}

/// <summary>The affected builds in one environment.</summary>
public sealed record UsageRow
{
    public required string Environment { get; init; }

    /// <summary>The cluster and the VMs too, when they are affected themselves.</summary>
    public required IReadOnlyList<BuildLink> Applications { get; init; }

    public required IReadOnlyList<BuildLink> Containers { get; init; }
}
