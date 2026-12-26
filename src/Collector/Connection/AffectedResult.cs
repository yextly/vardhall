namespace Yextly.Vardhall.Collector.Connection;

/// <summary>Where a vulnerability was found, under any of its names.</summary>
internal sealed record AffectedResult
{
    /// <summary>All the names of it, the one asked for included. Empty when nobody knows it.</summary>
    public required IReadOnlyList<string> Names { get; init; }

    /// <summary>The active builds that contain it.</summary>
    public required IReadOnlyList<AffectedBuild> Builds { get; init; }

    /// <summary>The obsolete builds that contain it. Nobody checks them any more, so there can be others.</summary>
    public required IReadOnlyList<string> ObsoleteBuilds { get; init; }

    /// <summary>The plugins that could know more, but that Vardhall is not allowed to ask.</summary>
    public IReadOnlyList<string> NotAsked { get; init; } = [];
}
