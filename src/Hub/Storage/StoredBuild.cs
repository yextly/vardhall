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
}
