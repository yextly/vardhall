namespace Yextly.Vardhall.Collector.Connection;

/// <summary>What a call of "vardhall link" or "vardhall unlink" changed, as paths.</summary>
internal sealed record LinkResult
{
    /// <summary>What did not run there before.</summary>
    public required IReadOnlyList<string> Added { get; init; }

    /// <summary>What does not run there any more, for example because another version replaced it.</summary>
    public required IReadOnlyList<string> Removed { get; init; }

    /// <summary>What was linked already. It counts from now on again.</summary>
    public required IReadOnlyList<string> Kept { get; init; }

    /// <summary>What was to be taken away, and was not linked.</summary>
    public required IReadOnlyList<string> NotLinked { get; init; }

    /// <summary>What was retired, and counts again because it runs there.</summary>
    public IReadOnlyList<string> Back { get; init; } = [];

    /// <summary>What was named as an application, and is a device that Vardhall knows as a VM now. The first path is the old one.</summary>
    public IReadOnlyList<RenamedItem> Renamed { get; init; } = [];

    /// <summary>What runs there and has no SBOM in the hub, so nobody checks it.</summary>
    public required IReadOnlyList<string> NotChecked { get; init; }

    /// <summary>The containers there whose applications nothing tells, although those of others like them are known.</summary>
    public required IReadOnlyList<string> ApplicationsNotKnown { get; init; }

    /// <summary>What a person should look at.</summary>
    public required IReadOnlyList<string> Problems { get; init; }
}

/// <param name="From">What the call named.</param>
/// <param name="To">What it is now.</param>
internal sealed record RenamedItem(string From, string To);
