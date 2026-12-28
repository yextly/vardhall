namespace Yextly.Vardhall.Collector.DependencyTrack;

/// <summary>A vulnerability in one component of one build.</summary>
internal sealed record Finding
{
    public required Guid Project { get; init; }

    public required ComponentName Component { get; init; }

    public required Vulnerability Vulnerability { get; init; }

    public string? Analyzer { get; init; }

    public DateTimeOffset? FoundAt { get; init; }

    /// <summary>What Dependency-Track compared with the entries of NVD. Null when it has none.</summary>
    public string? Cpe { get; init; }

    /// <summary>Null when it is no package of a Linux distribution, or its source is not known for sure.</summary>
    public SourcePackage? SourcePackage { get; init; }

    /// <summary>Whether the vulnerability is listed only for previews of this version, and this is the final one. Null when nobody looked.</summary>
    public bool? HasOnlyPreviews { get; init; }

    /// <summary>The name of the plugin that reported it. Null when Dependency-Track was read directly.</summary>
    public string? Plugin { get; init; }
}
