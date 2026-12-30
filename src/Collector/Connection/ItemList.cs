namespace Yextly.Vardhall.Collector.Connection;

/// <summary>What "vardhall ls" shows.</summary>
internal sealed record ItemList
{
    /// <summary>One, or for a folder all that are in it.</summary>
    public required IReadOnlyList<ItemEntry> Items { get; init; }

    /// <summary>What is wrong with all of them.</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];
}
