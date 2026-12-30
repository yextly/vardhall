using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;

namespace Yextly.Vardhall.Hub.Links;

/// <param name="Environment">Its name in small letters.</param>
/// <param name="Target">What runs there, without an SBOM in the hub.</param>
internal sealed record UncheckedItem(string Environment, LinkTarget Target);

/// <summary>Follows the links of the environments and clusters to everything that runs there. The pages, the commands and the worker all use it, so they cannot disagree.</summary>
internal sealed class PlaceUsage
{
    private readonly BundleLinks _links;
    private readonly ILookup<(string Name, string? Version), Bundle> _bundles;
    private readonly ILookup<(string Name, string? Version), HubProject> _containers;
    private readonly ILookup<(string Name, string? Version), HubProject> _applications;
    private readonly ILookup<string, HubProject> _clusters;
    private readonly Dictionary<string, Place> _clusterPlaces;
    private readonly ILookup<Guid, string> _placesOf;
    private readonly ILookup<(string Name, string? Version), string> _placesOfContainer;

    /// <param name="projects">Everything in the hub, inactive builds included.</param>
    /// <param name="links">What is inside of the bundles and containers.</param>
    /// <param name="places">The environments and clusters.</param>
    public PlaceUsage(IReadOnlyList<HubProject> projects, BundleLinks links, IReadOnlyList<Place> places)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(links);

        _links = links;
        _bundles = links.Bundles.ToLookup(x => BundleLinks.GetKey(x.Project.Name, x.Project.Version));
        _containers = projects.Where(x => x.IsContainer).ToLookup(x => BundleLinks.GetKey(x.Name, x.Version));
        _applications = projects.Where(x => x.IsApplication).ToLookup(x => BundleLinks.GetKey(x.Name, x.Version));
        // It has one version at a time. Two clusters can have names that differ only in their case
        _clusters = projects.Where(x => x.IsCluster && (x.LastImport != null))
            .GroupBy(x => x.Name, StringComparer.Ordinal)
            .Select(x => x.OrderByDescending(p => p.IsLatest).ThenByDescending(p => p.LastImport).First())
            .ToLookup(x => EnvironmentTags.Normalize(x.Name), StringComparer.Ordinal);
        Places = Place.Resolve(places, projects);
        _clusterPlaces = Places.Where(x => x.Kind == ItemKind.Cluster).ToDictionary(x => x.Name, StringComparer.Ordinal);

        var contents = Places.Select(x => (x.Name, Content: Follow(x))).ToList();
        _placesOf = contents.SelectMany(x => x.Content.Builds.Select(b => (Build: b, x.Name))).ToLookup(x => x.Build, x => x.Name);
        _placesOfContainer = contents.SelectMany(x => x.Content.Containers.Keys.Select(c => (Container: c, x.Name))).ToLookup(x => x.Container, x => x.Name);
        Unchecked = [.. contents.SelectMany(x => x.Content.Unchecked.Values.Select(t => new UncheckedItem(x.Name, t)))];
    }

    public IReadOnlyList<Place> Places { get; }

    /// <summary>The bundles, containers and applications that were linked, and the containers of the bundles, that have no SBOM.</summary>
    public IReadOnlyList<UncheckedItem> Unchecked { get; }

    /// <summary>The environments and clusters that use a build, directly or through what contains it.</summary>
    public IEnumerable<string> GetPlaces(HubProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return _placesOf[project.Uuid];
    }

    /// <summary>The same for a container, also when it has no SBOM.</summary>
    public IEnumerable<string> GetPlaces(ContainerReference container)
    {
        ArgumentNullException.ThrowIfNull(container);
        return _placesOfContainer[BundleLinks.GetKey(container.Name, container.Version)];
    }

    /// <summary>Everything that runs in a place, with what its cluster shares.</summary>
    public PlaceContent Follow(Place place)
    {
        ArgumentNullException.ThrowIfNull(place);

        var content = new PlaceContent();
        Add(content, place);
        // One level only, because a cluster is on no other cluster
        foreach (var cluster in place.Links.Where(x => x.Target.Kind == ItemKind.Cluster).Select(x => EnvironmentTags.Normalize(x.Target.Name)))
        {
            AddClusters(content, cluster);
            if (_clusterPlaces.TryGetValue(cluster, out var shared))
            {
                Add(content, shared);
            }
        }

        return content;
    }

    private void Add(PlaceContent content, Place place)
    {
        if (place.Kind == ItemKind.Cluster)
        {
            AddClusters(content, place.Name);
        }

        foreach (var target in place.Links.Select(x => x.Target))
        {
            var key = BundleLinks.GetKey(target.Name, target.Version);
            switch (target.Kind)
            {
                case ItemKind.Bundle:
                    AddUnlessKnown(content, target, _bundles[key].Select(x => x.Project));
                    foreach (var container in _bundles[key].SelectMany(x => x.Containers.Keys))
                    {
                        AddContainer(content, container);
                    }

                    break;
                case ItemKind.Container:
                    AddContainer(content, target.Container);
                    break;
                case ItemKind.Application:
                    AddUnlessKnown(content, target, _applications[key]);
                    break;
                default:
                    break;
            }
        }
    }

    private void AddClusters(PlaceContent content, string name) => content.Builds.UnionWith(_clusters[name].Select(x => x.Uuid));

    private void AddContainer(PlaceContent content, ContainerReference container)
    {
        var key = BundleLinks.GetKey(container.Name, container.Version);
        if (!content.Containers.TryAdd(key, container))
        {
            return;
        }

        AddUnlessKnown(content, LinkTarget.Create(container), _containers[key]);
        // Also when the container itself has no SBOM
        content.Builds.UnionWith(_links.GetApplications(container.Name, container.Version).SelectMany(_links.GetProjects).Select(x => x.Uuid));
    }

    private static void AddUnlessKnown(PlaceContent content, LinkTarget target, IEnumerable<HubProject> found)
    {
        var projects = found.ToList();
        content.Builds.UnionWith(projects.Select(x => x.Uuid));
        if (!projects.Exists(x => x.LastImport != null))
        {
            content.Unchecked.TryAdd(target.Key, target);
        }
    }
}

/// <summary>What runs in one place.</summary>
internal sealed class PlaceContent
{
    public HashSet<Guid> Builds { get; } = [];

    /// <summary>All of them, also those without an SBOM.</summary>
    public Dictionary<(string Name, string? Version), ContainerReference> Containers { get; } = [];

    public Dictionary<(ItemKind Kind, (string Name, string? Version) Key), LinkTarget> Unchecked { get; } = [];
}
