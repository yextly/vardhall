using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Collector.Environments;

/// <summary>Follows a container to its applications, and an application to its bundles. What a container says about itself counts before what a bundle says about it.</summary>
internal sealed class BundleLinks
{
    private readonly Dictionary<(string Name, string? Version), HashSet<ApplicationReference>> _applications = [];
    private readonly ILookup<(string Name, string? Version), Bundle> _bundles;
    private readonly ILookup<(string Name, string? Version), HubProject> _projects;
    private readonly HashSet<string> _shortNames;

    /// <param name="projects">Everything in the hub, inactive builds included.</param>
    /// <param name="bundles">All the bundles, inactive ones included.</param>
    /// <param name="contents">What the containers say about themselves.</param>
    public BundleLinks(IReadOnlyList<HubProject> projects, IReadOnlyList<Bundle> bundles, IReadOnlyList<ContainerContent> contents)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(bundles);
        ArgumentNullException.ThrowIfNull(contents);

        foreach (var (container, applications) in contents)
        {
            _applications[GetKey(container.Name, container.Version)] = [.. applications];
        }

        var own = _applications.Keys.ToHashSet();
        Bundles = own.Count == 0 ? bundles : [.. bundles.Select(x => x with { Containers = x.Containers.ToDictionary(c => c.Key, c => own.Contains(GetKey(c.Key.Name, c.Key.Version)) ? _applications[GetKey(c.Key.Name, c.Key.Version)] : c.Value) })];
        foreach (var (container, applications) in Bundles.SelectMany(x => x.Containers))
        {
            var key = GetKey(container.Name, container.Version);
            if (!_applications.TryAdd(key, [.. applications]))
            {
                _applications[key].UnionWith(applications);
            }
        }

        _bundles = Bundles
            .SelectMany(x => x.Containers.Values.SelectMany(a => a).Select(a => (Key: GetKey(a.Name, a.Version), Bundle: x)).DistinctBy(a => a.Key))
            .ToLookup(x => x.Key, x => x.Bundle);
        _shortNames = Bundles
            .SelectMany(x => x.Containers.Where(c => c.Value.Count > 0).Select(c => c.Key))
            .Concat(contents.Select(x => x.Container))
            .Select(x => GetShortName(x.Name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // An entry without an SBOM comes from a failed upload, and says nothing about the application
        var shipped = _applications.Values.SelectMany(x => x).Select(x => GetKey(x.Name, x.Version)).ToHashSet();
        _projects = projects
            .Where(x => x.IsApplication && (x.LastImport != null) && shipped.Contains(GetKey(x.Name, x.Version)))
            .ToLookup(x => GetKey(x.Name, x.Version));
        Applications = [.. _projects.SelectMany(x => x)];
    }

    /// <summary>All the bundles, with what the containers say about themselves.</summary>
    public IReadOnlyList<Bundle> Bundles { get; }

    /// <summary>The applications in the hub that at least one container ships. Where the others run is not known.</summary>
    public IReadOnlyList<HubProject> Applications { get; }

    /// <summary>What a container ships. Empty when neither its upload nor a bundle says it.</summary>
    public IReadOnlySet<ApplicationReference> GetApplications(string container, string? version) =>
        _applications.TryGetValue(GetKey(container, version), out var result) ? result : new HashSet<ApplicationReference>();

    public IEnumerable<HubProject> GetProjects(ApplicationReference application)
    {
        ArgumentNullException.ThrowIfNull(application);
        return _projects[GetKey(application.Name, application.Version)];
    }

    /// <summary>Whether a container ships an application, wherever that container is.</summary>
    public bool IsShipped(HubProject application)
    {
        ArgumentNullException.ThrowIfNull(application);
        return _projects.Contains(GetKey(application.Name, application.Version));
    }

    public IEnumerable<HubProject> GetBundles(HubProject application)
    {
        ArgumentNullException.ThrowIfNull(application);
        return _bundles[GetKey(application.Name, application.Version)].Select(x => x.Project);
    }

    /// <summary>The applications are known for another version of this container, or for one with a similar name, but not for this one.</summary>
    /// <remarks>A bundle that lists the container without applications does not count, because the link may have been forgotten or lost.</remarks>
    public bool IsLinkMissing(ContainerReference container)
    {
        ArgumentNullException.ThrowIfNull(container);
        return (GetApplications(container.Name, container.Version).Count == 0) && _shortNames.Contains(GetShortName(container.Name));
    }

    /// <summary>A registry does not distinguish upper and lower case in a name, but it does in a tag.</summary>
    public static (string Name, string? Version) GetKey(string name, string? version)
    {
        ArgumentNullException.ThrowIfNull(name);
        return (name.ToUpperInvariant(), version);
    }

    public static string GetShortName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name[(name.LastIndexOf('/') + 1)..];
    }
}
