namespace Yextly.Vardhall.Collector.DependencyTrack;

/// <summary>A vulnerability in one component of one build.</summary>
internal sealed record Finding
{
    public required Guid Project { get; init; }

    public required ComponentName Component { get; init; }

    public required Vulnerability Vulnerability { get; init; }

    public string? Analyzer { get; init; }

    public DateTimeOffset? FoundAt { get; init; }

    /// <summary>The name of the plugin that reported it. Null when Dependency-Track was read directly.</summary>
    public string? Plugin { get; init; }
}
