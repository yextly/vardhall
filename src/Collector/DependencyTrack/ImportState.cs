namespace Yextly.Vardhall.Collector.DependencyTrack;

/// <summary>What became of an SBOM after the hub accepted it.</summary>
internal enum ImportState
{
    Running,
    Completed,
    Failed,

    /// <summary>There is no such import, or it ended too long ago. Never a success.</summary>
    Unknown,
}
