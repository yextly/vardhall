namespace Yextly.Vardhall.Hub.Storage;

/// <summary>A rule that somebody wrote.</summary>
internal sealed class StoredRule
{
    /// <summary>It changes nothing, and the page says what it matches.</summary>
    public const string OnlyCounts = "Count";

    public const string Off = "Off";

    public required Guid Id { get; init; }

    public required string Name { get; set; }

    public required string Reason { get; set; }

    /// <summary>As text, because a newer version can have others.</summary>
    public required string Mode { get; set; }

    /// <summary>JSON with everything that says what the rule does, so an older version sees when it does not know something.</summary>
    public required string Scope { get; set; }

    public required string ChangedBy { get; set; }

    public required DateTimeOffset ChangedAt { get; set; }

    /// <summary>PostgreSQL changes it with the row.</summary>
    public uint Version { get; init; }

    /// <summary>Only a newer version turns a rule on. This one cannot know what else a mode does that it does not know.</summary>
    public bool IsOn => Mode is not (OnlyCounts or Off);
}
