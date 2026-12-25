namespace Yextly.Vardhall.Collector.DotNet;

/// <summary>A published application: its own description, and the files delivered with it.</summary>
internal sealed record PublishedApplication
{
    /// <summary>File name without extension, which is also the name of the executable.</summary>
    public required string Name { get; init; }

    /// <summary>Folder relative to the scanned one. Empty for the scanned folder itself.</summary>
    public required string Folder { get; init; }

    /// <summary>Path of the single-file executable relative to the scanned folder, or null when it is not a single file.</summary>
    public required string? SingleFilePath { get; init; }

    public required byte[] DependenciesJson { get; init; }

    public required byte[]? RuntimeConfigurationJson { get; init; }

    /// <summary>Files inside the executable. Empty when the application is not a single file.</summary>
    public required IReadOnlyList<PublishedFile> BundledFiles { get; init; }
}
