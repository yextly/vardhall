using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Expiry;

/// <summary>Until when a build counts by itself, without anything that leads to it.</summary>
/// <param name="Build">A bundle, container, application or VM. It has no id of Dependency-Track, because it can be deleted and uploaded again.</param>
/// <param name="EndsAt">The end of its own time.</param>
/// <param name="RenewedAt">When somebody uploaded or renewed it last.</param>
/// <param name="RenewedBy">The key, or Vardhall itself.</param>
/// <param name="AnnouncedAt">Since when the pages say that it ends. Null when they do not.</param>
internal sealed record BuildTime(LinkTarget Build, DateTimeOffset EndsAt, DateTimeOffset RenewedAt, string RenewedBy, DateTimeOffset? AnnouncedAt)
{
    /// <summary>Whether somebody asked for it. Vardhall gives the first time to each build by itself.</summary>
    public bool IsAskedFor => RenewedBy != AuditLog.System;

    /// <summary>When somebody ended it, whatever its time was. Null when nobody did.</summary>
    public DateTimeOffset? RetiredAt { get; init; }

    public string? RetiredBy { get; init; }

    /// <summary>The version lines that a retired build had, such as 1.4. Dependency-Track deletes it, and the build before it still does not take its place.</summary>
    public IReadOnlyList<string> RetiredLines { get; init; } = [];

    /// <summary>The last import of a retired build.</summary>
    public DateTimeOffset? RetiredImport { get; init; }
}

/// <summary>What is kept about a build that somebody ends.</summary>
/// <param name="Build">A bundle, container, application, cluster or VM.</param>
/// <param name="Lines">Its version lines, such as 1.4.</param>
/// <param name="LastImport">When its last SBOM was imported.</param>
internal sealed record Retirement(LinkTarget Build, IReadOnlyList<string> Lines, DateTimeOffset? LastImport)
{
    /// <summary>One for each stored row, because two names that differ only in their case share one.</summary>
    public static IReadOnlyList<Retirement> Create(IEnumerable<HubProject> projects) =>
        [.. projects.GroupBy(x => ExpiryRecord.CreateTarget(x).Key).Select(x => new Retirement(ExpiryRecord.CreateTarget(x.First()), [.. x.SelectMany(VersionLines.GetLines).Distinct(StringComparer.OrdinalIgnoreCase)], x.Max(p => p.LastImport)))];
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

    /// <summary>Whether the tag that earlier versions had for this is in <see cref="Builds"/>. Until then, the tag counts.</summary>
    public bool HasRetirements { get; init; }

    /// <summary>Whether something can end.</summary>
    public bool IsCounting => (Mode != CheckMode.Off) && (StartedAt != null);

    /// <summary>Whether what is over becomes inactive.</summary>
    public bool IsOn => (Mode == CheckMode.On) && (StartedAt != null);

    public BuildTime? Find(HubProject project)
    {
        var target = CreateTarget(project);
        return Builds.GetValueOrDefault(target.Key)
            // An earlier version knew a device as an application, and somebody could retire it
            ?? (project.IsVm && (project.Version != null) && Builds.GetValueOrDefault((target with { Kind = ItemKind.Application }).Key) is { RetiredAt: not null } time ? time : null);
    }

    /// <summary>What the build is called in <see cref="Builds"/>.</summary>
    public LinkTarget GetStored(HubProject project) => Find(project)?.Build ?? CreateTarget(project);

    /// <summary>Whether somebody ended it. It is still checked while something that runs has it inside.</summary>
    public bool IsRetired(HubProject project) => (Find(project)?.RetiredAt != null) || (!HasRetirements && VersionLines.IsMarkedForPruning(project));

    /// <summary>Whether a tag of an earlier version ended it, and nobody with a key.</summary>
    public bool IsRetiredByTag(HubProject project) => IsRetired(project) && ((Find(project)?.RetiredBy ?? AuditLog.System) == AuditLog.System);

    /// <summary>The retired builds that Dependency-Track deleted. They still count when somebody looks for the newest one.</summary>
    public IReadOnlyList<HubProject> GetDeleted(ItemKind kind, IEnumerable<HubProject> projects)
    {
        var known = projects.Select(x => CreateTarget(x).Key).ToHashSet();
        return [.. Builds.Values.Where(x => (x.Build.Kind == kind) && (x.RetiredAt != null) && (x.RetiredLines.Count > 0) && !known.Contains(x.Build.Key)).Select(x => new HubProject
        {
            Uuid = Guid.Empty,
            Name = x.Build.Name,
            Version = x.Build.Version,
            IsContainer = kind == ItemKind.Container,
            IsBundle = kind == ItemKind.Bundle,
            IsLatest = false,
            IsActive = false,
            LastImport = x.RetiredImport,
            Tags = [.. x.RetiredLines.Select(l => VersionLines.TagPrefix + l)],
        })];
    }

    /// <summary>What a build is called here. An entry without a version has an empty one.</summary>
    public static LinkTarget CreateTarget(HubProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return new LinkTarget(project.Kind, project.Name, project.Version ?? "");
    }

    /// <summary>A cluster has one version at a time, a device with a version stays until the VM has an SBOM, and an entry without one has nothing to check.</summary>
    public static bool CanEnd(HubProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return !project.IsCluster && !(project.IsVm && (project.Version != null)) && (project.LastImport != null);
    }
}
