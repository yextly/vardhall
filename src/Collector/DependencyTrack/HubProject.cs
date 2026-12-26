namespace Yextly.Vardhall.Collector.DependencyTrack;

/// <summary>A build stored in Dependency-Track.</summary>
internal sealed record HubProject
{
    public required Guid Uuid { get; init; }

    public required string Name { get; init; }

    public string? Version { get; init; }

    public required bool IsContainer { get; init; }

    /// <summary>Lists what is delivered together, instead of the content of one build.</summary>
    public bool IsBundle { get; init; }

    /// <summary>The hub does not know what it is, because no SBOM was ever imported. A failed upload leaves such an entry.</summary>
    public bool IsEmpty { get; init; }

    public required bool IsLatest { get; init; }

    public required bool IsActive { get; init; }

    /// <summary>When its last SBOM was imported. Null when it has none.</summary>
    public DateTimeOffset? LastImport { get; init; }

    /// <summary>When Dependency-Track last looked for vulnerabilities in it. Null when it never did.</summary>
    public DateTimeOffset? LastAnalysis { get; init; }

    public required IReadOnlyList<string> Tags { get; init; }

    /// <summary>Everything that is neither a container nor a bundle.</summary>
    public bool IsApplication => !IsContainer && !IsBundle;

    public override string ToString() => $"{Name}:{Version}";
}
