using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Expiry;

/// <summary>Until when a build counts by itself, without anything that leads to it.</summary>
/// <param name="Build">A bundle, container or application. It has no id of Dependency-Track, because it can be deleted and uploaded again.</param>
/// <param name="EndsAt">The end of its own time.</param>
/// <param name="RenewedAt">When somebody uploaded or renewed it last.</param>
/// <param name="RenewedBy">The key, or Vardhall itself.</param>
/// <param name="AnnouncedAt">Since when the pages say that it ends. Null when they do not.</param>
internal sealed record BuildTime(LinkTarget Build, DateTimeOffset EndsAt, DateTimeOffset RenewedAt, string RenewedBy, DateTimeOffset? AnnouncedAt)
{
    /// <summary>Whether somebody asked for it. Vardhall gives the first time to each build by itself.</summary>
    public bool IsAskedFor => RenewedBy != AuditLog.System;
}

/// <summary>What is kept about the expiry, apart from the links.</summary>
internal sealed record ExpiryRecord
{
    /// <summary>It starts with counting, so people see what would happen before it does.</summary>
    public CheckMode Mode { get; init; } = CheckMode.Count;

    public string? ChangedBy { get; init; }

    public DateTimeOffset? ChangedAt { get; init; }

    /// <summary>When every active build got its first time. Null before, and then nothing ends.</summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>When Vardhall last looked at all the times. While it does not, nobody can see an announcement.</summary>
    public DateTimeOffset? LastRoundAt { get; init; }

    public IReadOnlyDictionary<(ItemKind Kind, (string Name, string? Version) Key), BuildTime> Builds { get; init; } = new Dictionary<(ItemKind, (string, string?)), BuildTime>();

    /// <summary>Whether something can end.</summary>
    public bool IsCounting => (Mode != CheckMode.Off) && (StartedAt != null);

    public BuildTime? Find(HubProject project) => Builds.GetValueOrDefault(CreateTarget(project).Key);

    /// <summary>What a build is called here. An entry without a version has an empty one.</summary>
    public static LinkTarget CreateTarget(HubProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return new LinkTarget(project.IsBundle ? ItemKind.Bundle : project.IsContainer ? ItemKind.Container : ItemKind.Application, project.Name, project.Version ?? "");
    }

    /// <summary>A cluster has one version at a time, and an entry without an SBOM has nothing to check.</summary>
    public static bool CanEnd(HubProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return !project.IsCluster && (project.LastImport != null);
    }
}
