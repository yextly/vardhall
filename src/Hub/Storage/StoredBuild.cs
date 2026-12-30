using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Storage;

/// <summary>Until when a build counts by itself.</summary>
internal sealed class StoredBuild
{
    public required ItemKind Kind { get; init; }

    /// <summary>The name in capital letters, because two names that differ only in their case are the same.</summary>
    public required string Key { get; init; }

    /// <summary>Empty when it has none.</summary>
    public required string Version { get; init; }

    public required string Name { get; init; }

    public required DateTimeOffset EndsAt { get; set; }

    public required DateTimeOffset RenewedAt { get; set; }

    /// <summary>The key, or Vardhall itself.</summary>
    public required string RenewedBy { get; set; }

    /// <summary>Since when the pages say that it ends. Null when they do not.</summary>
    public DateTimeOffset? AnnouncedAt { get; set; }

    /// <summary>When somebody ended it. Null when nobody did.</summary>
    public DateTimeOffset? RetiredAt { get; set; }

    /// <summary>The key, or Vardhall itself for what an earlier version had.</summary>
    public string? RetiredBy { get; set; }

    /// <summary>The version lines that a retired build had, one in each line. Null when it had none.</summary>
    public string? RetiredLines { get; set; }

    /// <summary>The last import of a retired build.</summary>
    public DateTimeOffset? RetiredImport { get; set; }
}

/// <summary>The one row about the expiry as a whole. The set-up makes it.</summary>
internal sealed class StoredExpiry
{
    public const int OnlyId = 1;

    public int Id { get; init; } = OnlyId;

    public required CheckMode Mode { get; set; }

    public string? ChangedBy { get; set; }

    public DateTimeOffset? ChangedAt { get; set; }

    /// <summary>When every active build got its first time.</summary>
    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? LastRoundAt { get; set; }

    /// <summary>When the tags of earlier versions became retirements. Nobody reads the tags after that.</summary>
    public DateTimeOffset? RetirementsTakenOverAt { get; set; }
}
