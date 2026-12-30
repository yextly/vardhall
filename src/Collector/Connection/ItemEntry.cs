namespace Yextly.Vardhall.Collector.Connection;

internal sealed record ItemEntry
{
    public required string Path { get; init; }

    public required IReadOnlyList<ItemNote> Notes { get; init; }

    /// <summary>What is inside, or what leads to it. Always empty in the list of a folder.</summary>
    public required IReadOnlyList<ItemEntry> Items { get; init; }
}
