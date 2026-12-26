using System.Collections.Concurrent;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Web.Reading;

/// <summary>What the hub said at one moment, with the links between the entries.</summary>
internal sealed class Snapshot
{
    private readonly Dictionary<Guid, HubProject> _byId;
    private readonly ILookup<(bool IsContainer, string Name), HubProject> _byName;
    private readonly ILookup<(string Name, string? Version), HubProject> _containers;
    private readonly ILookup<Guid, HubProject> _containersOf;
    private readonly ILookup<(string Name, string? Version), Bundle> _bundlesOfContainer;
    private readonly Dictionary<Guid, IReadOnlyList<string>> _environments;
    private readonly ILookup<Guid, Finding>? _findings;
    private readonly ILookup<Guid, UncheckedComponent>? _unchecked;

    public Snapshot(DateTimeOffset readAt, IReadOnlyList<HubProject> projects, IReadOnlyList<Bundle> bundles, IReadOnlyList<Finding>? findings, IReadOnlyList<UncheckedComponent>? uncheckedComponents, IReadOnlyList<string> problems)
    {
        ReadAt = readAt;
        Projects = projects;
        Bundles = bundles;
        Findings = findings;
        Problems = problems;
        Links = new BundleLinks(projects, bundles);

        _byId = projects.ToDictionary(x => x.Uuid);
        _byName = projects.Where(x => !x.IsBundle && HasSbom(x)).ToLookup(x => (x.IsContainer, x.Name.ToUpperInvariant()));
        _containers = projects.Where(x => x.IsContainer && HasSbom(x)).ToLookup(x => BundleLinks.GetKey(x.Name, x.Version));
        _containersOf = projects
            .Where(x => x.IsContainer)
            .SelectMany(x => Links.GetApplications(x.Name, x.Version).SelectMany(Links.GetProjects).Select(a => (a.Uuid, Container: x)))
            .ToLookup(x => x.Uuid, x => x.Container);
        _bundlesOfContainer = bundles
            .SelectMany(x => x.Containers.Keys.Select(c => (Key: BundleLinks.GetKey(c.Name, c.Version), Bundle: x)).DistinctBy(c => c.Key))
            .ToLookup(x => x.Key, x => x.Bundle);
        _findings = findings?.ToLookup(x => x.Project);
        _unchecked = uncheckedComponents?.ToLookup(x => x.Project);

        // An application gets the tags of its containers only at the next "vardhall mark"
        _environments = projects.ToDictionary(
            x => x.Uuid,
            x => (IReadOnlyList<string>)[.. _containersOf[x.Uuid].Prepend(x)
                .SelectMany(p => p.Tags)
                .Where(UsagePlanner.IsEnvironmentTag)
                .Select(t => t[UsagePlanner.TagPrefix.Length..].Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)]);
        Environments = _environments.Values
            .SelectMany(x => x)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public DateTimeOffset ReadAt { get; }

    /// <summary>Everything in the hub, obsolete builds included.</summary>
    public IReadOnlyList<HubProject> Projects { get; }

    public IReadOnlyList<Bundle> Bundles { get; }

    public BundleLinks Links { get; }

    /// <summary>Null when they could not be read.</summary>
    public IReadOnlyList<Finding>? Findings { get; }

    /// <summary>What could not be read, in words for the reader of a page.</summary>
    public IReadOnlyList<string> Problems { get; }

    /// <summary>Whether what the hub could not check was read.</summary>
    public bool KnowsUnchecked => _unchecked != null;

    public IReadOnlyList<string> Environments { get; }

    /// <summary>The components of the builds that somebody opened.</summary>
    public ConcurrentDictionary<Guid, IReadOnlyList<BuildComponent>> Components { get; } = [];

    /// <summary>An entry without an import comes from a failed upload, and says nothing about the build.</summary>
    public static bool HasSbom(HubProject project) => project.LastImport != null;

    public HubProject? Find(Guid id) => _byId.GetValueOrDefault(id);

    /// <summary>The environments that use a build, through its containers too.</summary>
    public IReadOnlyList<string> GetEnvironments(HubProject project) => _environments[project.Uuid];

    public bool IsInUse(HubProject project) => _environments[project.Uuid].Count > 0;

    public bool IsUsedIn(HubProject project, string environment) => _environments[project.Uuid].Contains(environment, StringComparer.OrdinalIgnoreCase);

    /// <summary>The containers that ship an application.</summary>
    public IEnumerable<HubProject> GetContainers(HubProject application) => _containersOf[application.Uuid];

    public IEnumerable<HubProject> GetContainers(ContainerReference container) => _containers[BundleLinks.GetKey(container.Name, container.Version)];

    public IEnumerable<HubProject> GetBundles(HubProject project) =>
        project.IsContainer ? _bundlesOfContainer[BundleLinks.GetKey(project.Name, project.Version)].Select(x => x.Project) : Links.GetBundles(project);

    /// <summary>All the versions of the same application or container, itself included.</summary>
    public IEnumerable<HubProject> GetVersions(HubProject project) => _byName[(project.IsContainer, project.Name.ToUpperInvariant())];

    public HubProject? GetNewest(HubProject project) => GetVersions(project).FirstOrDefault(x => x.IsLatest);

    /// <summary>Null when they are not known: they could not be read, or the hub does not check this build.</summary>
    public IReadOnlyList<Finding>? GetFindings(HubProject project) =>
        (_findings == null) || !project.IsActive || !HasSbom(project) ? null : [.. _findings[project.Uuid]];

    public int? CountFindings(HubProject project) => GetFindings(project)?.DistinctBy(FindingKey.Create).Count();

    /// <summary>Null when they could not be read.</summary>
    public IEnumerable<UncheckedComponent>? GetUnchecked(HubProject project) => _unchecked?[project.Uuid];

    /// <summary>The different components of these builds that were not checked. Null when they could not be read.</summary>
    public (int? NotChecked, int? NotIdentified) CountUnchecked(IEnumerable<HubProject> projects)
    {
        if (_unchecked == null)
        {
            return (null, null);
        }

        var components = projects.SelectMany(x => _unchecked[x.Uuid]).DistinctBy(x => x.Component).ToList();
        return (components.Count(x => x.IsIdentified), components.Count(x => !x.IsIdentified));
    }

    public BuildLink CreateLink(HubProject project) => new()
    {
        Id = project.Uuid,
        Kind = project.IsBundle ? BuildKind.Bundle : project.IsContainer ? BuildKind.Container : BuildKind.Application,
        Name = project.Name,
        Version = project.Version ?? "",
        IsActive = project.IsActive,
    };

    public BuildLink CreateLink(ContainerReference container) =>
        GetContainers(container).FirstOrDefault() is { } project ? CreateLink(project) : new BuildLink { Kind = BuildKind.Container, Name = container.Name, Version = container.Version };

    public BuildLink CreateLink(ApplicationReference application) =>
        Links.GetProjects(application).FirstOrDefault() is { } project ? CreateLink(project) : new BuildLink { Kind = BuildKind.Application, Name = application.Name, Version = application.Version };

    public IReadOnlyList<BuildLink> CreateLinks(IEnumerable<HubProject> projects) => Sort(projects.DistinctBy(x => x.Uuid).Select(CreateLink));

    public static IReadOnlyList<BuildLink> Sort(IEnumerable<BuildLink> builds) =>
        [.. builds.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Version, StringComparer.OrdinalIgnoreCase)];
}
