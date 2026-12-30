namespace Yextly.Vardhall.Collector.Connection;

internal sealed record ItemEntry
{
    public required string Path { get; init; }

    public required IReadOnlyList<ItemNote> Notes { get; init; }

    /// <summary>For a build that was asked for, and for what somebody reported in an environment or a cluster. Null for the rest, which counts as long as what leads to it.</summary>
    public ItemTime? Time { get; init; }

    /// <summary>What is inside, or what leads to it. Always empty in the list of a folder.</summary>
    public required IReadOnlyList<ItemEntry> Items { get; init; }
}
