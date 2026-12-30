namespace Yextly.Vardhall.Collector.Connection;

/// <summary>What a call of "vardhall renew" did.</summary>
internal sealed record RenewResult
{
    public required IReadOnlyList<RenewedItem> Renewed { get; init; }

    /// <summary>What a folder or an environment has, and was left as it is.</summary>
    public required IReadOnlyList<SkippedItem> Skipped { get; init; }
}

/// <param name="Path">What it is.</param>
/// <param name="Place">Where it runs. Null for the time of a build itself.</param>
/// <param name="Until">Until when it counts now.</param>
/// <param name="Stays">Whether it counts without that time too, because something keeps it, such as being one of the newest builds.</param>
internal sealed record RenewedItem(string Path, string? Place, DateTimeOffset Until, bool Stays = false);

/// <param name="Path">What it is.</param>
/// <param name="Place">Where it ran. Null for the time of a build itself.</param>
/// <param name="Reason">Why nothing changed.</param>
/// <param name="NeedsAttention">Whether a person should look at it.</param>
internal sealed record SkippedItem(string Path, string? Place, string Reason, bool NeedsAttention);
