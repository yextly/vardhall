using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.SignIn;

namespace Yextly.Vardhall.Hub.Links;

/// <summary>An environment or a cluster, with what runs there.</summary>
internal sealed record Place
{
    public const int MaximumName = 500;

    public required ItemKind Kind { get; init; }

    /// <summary>In small letters, and never the same for an environment and a cluster.</summary>
    public required string Name { get; init; }

    /// <summary>False when it comes from a tag, which does not say whether it is an environment or a cluster.</summary>
    public required bool IsKindKnown { get; init; }

    /// <summary>What the last list of containers says about its own time. An older one is not news.</summary>
    public DateTimeOffset? LastFile { get; init; }

    public required IReadOnlyList<PlaceLink> Links { get; init; }

    public string Path => ItemPath.Create(Kind, Name).ToString();

    /// <summary>A place that is not known to be an environment is a cluster when there is an SBOM of a cluster with its name.</summary>
    public static IReadOnlyList<Place> Resolve(IReadOnlyList<Place> places, IReadOnlyList<HubProject> projects)
    {
        ArgumentNullException.ThrowIfNull(places);

        var clusters = projects.Where(x => x.IsCluster).Select(x => EnvironmentTags.Normalize(x.Name))
            .Concat(places.SelectMany(x => x.Links).Where(x => x.Target.Kind == ItemKind.Cluster).Select(x => EnvironmentTags.Normalize(x.Target.Name)))
            .ToHashSet(StringComparer.Ordinal);
        return [.. places.Select(x => !x.IsKindKnown && clusters.Contains(x.Name) ? x with { Kind = ItemKind.Cluster } : x)];
    }
}

/// <summary>Says that something runs in a place.</summary>
internal sealed record PlaceLink
{
    public required LinkTarget Target { get; init; }

    /// <summary>When it was certainly so: the time of the call, or of the list. Null when that is not known.</summary>
    public required DateTimeOffset? DataFrom { get; init; }

    public required DateTimeOffset RenewedAt { get; init; }

    /// <summary>The key, or Vardhall itself.</summary>
    public required string RenewedBy { get; init; }

    /// <summary>Whether somebody reported it. Vardhall took over the first ones by itself.</summary>
    public bool IsAskedFor => RenewedBy != AuditLog.System;

    /// <summary>Until when it counts without a new report.</summary>
    public required DateTimeOffset EndsAt { get; init; }

    /// <summary>Since when the pages say that it ends. Null when they do not.</summary>
    public DateTimeOffset? AnnouncedAt { get; init; }
}
