namespace Yextly.Vardhall.Collector.Connection;

/// <summary>What a call of "vardhall retire" did.</summary>
internal sealed record RetireResult
{
    /// <summary>The paths that ended, or that came back.</summary>
    public required IReadOnlyList<string> Changed { get; init; }

    /// <summary>What was left as it is.</summary>
    public required IReadOnlyList<SkippedItem> Skipped { get; init; }

    /// <summary>What a person should look at.</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];

    /// <summary>A folder was named, and nothing says that everything in it can go. So nothing changed.</summary>
    public bool NeedsRecursive { get; init; }
}
