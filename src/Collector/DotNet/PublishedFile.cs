namespace Vardhall.Collector.DotNet;

/// <summary>A delivered file, on disk or inside a single-file executable.</summary>
internal sealed record PublishedFile
{
    /// <summary>Path with forward slashes, relative to the scanned folder or to the executable that contains it.</summary>
    public required string Path { get; init; }

    /// <summary>Full name on disk, or null when the file is inside a single-file executable.</summary>
    public required string? DiskFileName { get; init; }

    public required Func<Stream> Open { get; init; }
}
