namespace Yextly.Vardhall.Collector.Hub;

/// <summary>What became of an SBOM after the hub accepted it.</summary>
internal enum ImportState
{
    Running,
    Completed,
    Failed,
}
