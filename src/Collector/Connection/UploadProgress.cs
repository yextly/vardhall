using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Collector.Connection;

internal sealed record UploadProgress
{
    public required ImportState State { get; init; }
}
