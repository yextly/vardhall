namespace Yextly.Vardhall.Web.Client.Contracts;

/// <summary>How near the end of a build, or of a report about an environment, is.</summary>
public enum EndState
{
    Live,

    /// <summary>In less time than <see cref="LimitNames.ExpiryWarning"/>.</summary>
    Soon,

    /// <summary>It is over, and nobody renewed it.</summary>
    Over,
}

/// <summary>What the page about the expiry shows.</summary>
public sealed record ExpiryInfo
{
    public required CheckMode Mode { get; init; }

    /// <summary>Null when nobody ever changed it.</summary>
    public string? ChangedBy { get; init; }

    public DateTimeOffset? ChangedAt { get; init; }

    /// <summary>Whether everything got its first time already. That happens a few minutes after the start.</summary>
    public required bool HasStarted { get; init; }

    /// <summary>The reports about environments, clusters and VMs that end soon or are over, the first ones first.</summary>
    public required IReadOnlyList<ReportedItem> Reports { get; init; }

    /// <summary>The active builds that end soon or are over, the first ones first.</summary>
    public required IReadOnlyList<EndingBuild> Builds { get; init; }

    /// <summary>The builds that would end, and stay because something is not known.</summary>
    public required IReadOnlyList<KeptBuild> Kept { get; init; }
}

/// <summary>Somebody reported that this runs in an environment or a cluster, or on a VM.</summary>
/// <param name="Place">The name of the environment, cluster or VM.</param>
/// <param name="Path">What runs there, as the commands write it.</param>
/// <param name="Build">Null when the hub has no SBOM of it.</param>
/// <param name="EndsAt">Until when it counts without a new report.</param>
/// <param name="State">How near that is.</param>
/// <param name="RenewedAt">When it was reported or renewed last.</param>
/// <param name="RenewedBy">By which key.</param>
public sealed record ReportedItem(string Place, string Path, BuildLink? Build, DateTimeOffset EndsAt, EndState State, DateTimeOffset RenewedAt, string RenewedBy)
{
    /// <summary>When the place is a VM.</summary>
    public BuildLink? Vm { get; init; }
}

/// <param name="Build">Which one.</param>
/// <param name="EndsAt">When its own time is over, and nothing has it inside any more.</param>
/// <param name="State">How near that is.</param>
public sealed record EndingBuild(BuildLink Build, DateTimeOffset EndsAt, EndState State);

/// <param name="Build">Which one.</param>
/// <param name="Reason">Why it stays.</param>
public sealed record KeptBuild(BuildLink Build, string Reason);

/// <summary>Until when a build counts.</summary>
/// <param name="EndsAt">Null when it stays without a new report.</param>
/// <param name="State">How near that is.</param>
/// <param name="Reason">Why it stays, although its time says something else. Null when there is no doubt.</param>
public sealed record BuildTimes(DateTimeOffset? EndsAt, EndState State, string? Reason);

/// <param name="Mode">What the expiry does from now on. A request without it is refused.</param>
public sealed record ExpiryChange(CheckMode? Mode);
