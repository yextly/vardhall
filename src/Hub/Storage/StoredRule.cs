using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Storage;

/// <summary>A rule that somebody wrote.</summary>
internal sealed class StoredRule
{
    /// <summary>It changes nothing, and the page says what it matches.</summary>
    public const string OnlyCounts = "Count";

    public const string Off = "Off";

    /// <summary>It sets aside, or marks as urgent.</summary>
    public const string On = "On";

    public required Guid Id { get; init; }

    public required string Name { get; set; }

    public required string Reason { get; set; }

    /// <summary>As text, because a newer version can have others.</summary>
    public required string Mode { get; set; }

    /// <summary>JSON with everything that says what the rule does, so an older version sees when it does not know something.</summary>
    public required string Scope { get; set; }

    /// <summary>The name of the file that it came from. Null when a person wrote it on the page.</summary>
    public string? Source { get; set; }

    public required string ChangedBy { get; set; }

    public required DateTimeOffset ChangedAt { get; set; }

    /// <summary>PostgreSQL changes it with the row.</summary>
    public uint Version { get; init; }

    /// <summary>Also with a mode that only a newer version knows, because nobody knows here what it does.</summary>
    public bool IsOn => Mode is not (OnlyCounts or Off);

    /// <summary>Null when this version does not know it.</summary>
    public CheckMode? KnownMode => Mode switch { On => CheckMode.On, OnlyCounts => CheckMode.Count, Off => CheckMode.Off, _ => null };

    public static string GetMode(CheckMode mode) => mode switch { CheckMode.On => On, CheckMode.Count => OnlyCounts, _ => Off };
}
