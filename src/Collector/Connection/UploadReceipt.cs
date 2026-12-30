namespace Yextly.Vardhall.Collector.Connection;

/// <summary>The hub took an SBOM. Whether it was imported is another question.</summary>
internal sealed record UploadReceipt
{
    /// <summary>To ask for the end of the import.</summary>
    public required Guid Id { get; init; }

    /// <summary>The path of the build.</summary>
    public string? Path { get; init; }

    /// <summary>Until when it counts by itself. Null when it stays.</summary>
    public DateTimeOffset? Until { get; init; }

    /// <summary>What the sender should know, such as a bundle that says something different.</summary>
    public required IReadOnlyList<string> Notes { get; init; }
}
