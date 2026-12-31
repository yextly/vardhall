namespace Yextly.Vardhall.Web.Client.Contracts;

public sealed record SearchResult
{
    public required string Query { get; init; }

    /// <summary>Set when the text is the number of a vulnerability.</summary>
    public VulnerabilityHit? Vulnerability { get; init; }

    public required IReadOnlyList<ComponentHit> Components { get; init; }

    /// <summary>The applications, containers, VMs and bundles with that name.</summary>
    public required IReadOnlyList<BuildHit> Builds { get; init; }

    /// <summary>How many places have such a component, when they are too many to show. The components are then only those with exactly that name, or none.</summary>
    public int? TooMany { get; init; }
}

public sealed record VulnerabilityHit
{
    /// <summary>False when the hub does not know the number, so nothing can be said about it.</summary>
    public required bool IsKnown { get; init; }

    public required IReadOnlyList<string> Names { get; init; }

    public required IReadOnlyList<UsageRow> Usage { get; init; }

    public required IReadOnlyList<BuildLink> Unused { get; init; }

    public required int ObsoleteBuilds { get; init; }
}

public sealed record ComponentHit
{
    public required string Name { get; init; }

    /// <summary>The type of the package, such as nuget. Null when it has no package URL.</summary>
    public string? Type { get; init; }

    public required IReadOnlyList<ComponentVersion> Versions { get; init; }
}

public sealed record ComponentVersion
{
    public required string Version { get; init; }

    /// <summary>The worst finding. Null when there is none, or when the findings are not known.</summary>
    public Rating? Rating { get; init; }

    /// <summary>Null when the findings could not be read.</summary>
    public required IReadOnlyList<string>? Vulnerabilities { get; init; }

    public required IReadOnlyList<UsageRow> Usage { get; init; }

    /// <summary>The active builds that contain it and are in no environment.</summary>
    public required IReadOnlyList<BuildLink> Unused { get; init; }
}

public sealed record BuildHit
{
    public required BuildLink Build { get; init; }

    public required IReadOnlyList<string> Environments { get; init; }
}
