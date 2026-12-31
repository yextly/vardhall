using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;

namespace Yextly.Vardhall.Hub.Links;

/// <param name="Environment">Its name in small letters.</param>
/// <param name="Target">What runs there, without an SBOM in the hub.</param>
internal sealed record UncheckedItem(string Environment, LinkTarget Target);

/// <summary>Follows the links of the environments, clusters and VMs to everything that runs there. The pages, the commands and the worker all use it, so they cannot disagree.</summary>
internal sealed class PlaceUsage
{
    private readonly BundleLinks _links;
    private readonly ILookup<(string Name, string? Version), Bundle> _bundles;
    private readonly ILookup<(string Name, string? Version), HubProject> _containers;
    private readonly ILookup<(string Name, string? Version), HubProject> _applications;
    private readonly ILookup<string, HubProject> _clusters;
    private readonly Dictionary<string, HubProject> _vms;
    private readonly Dictionary<(string Name, string? Version), HubProject> _devices;
    private readonly Dictionary<(ItemKind Kind, string Name), Place> _places;
    private readonly ILookup<Guid, string> _placesOf;
    // The environments and clusters that have each VM
    private readonly Dictionary<string, HashSet<string>> _having;
    // The same for those that something runs on
    private readonly Dictionary<string, HashSet<string>> _around;
    private readonly ILookup<(string Name, string? Version), string> _placesOfContainer;

    /// <param name="projects">Everything in the hub, inactive builds included.</param>
    /// <param name="links">What is inside of the bundles and containers.</param>
    /// <param name="places">The environments, clusters and VMs.</param>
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
        // It has one SBOM, and the devices with a version are from before
        _vms = projects.Where(x => x.IsVm)
            .GroupBy(x => EnvironmentTags.Normalize(x.Name), StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.OrderBy(p => p.LastImport == null).ThenBy(p => p.Version != null).ThenByDescending(p => p.LastImport).First(), StringComparer.Ordinal);
        _devices = projects.Where(x => x.IsVm && (x.Version != null)).GroupBy(x => BundleLinks.GetKey(x.Name, x.Version)).ToDictionary(x => x.Key, x => x.MaxBy(p => p.LastImport)!);
        OldDevices = _devices.Keys.Where(x => !_applications.Contains(x)).ToHashSet();
        Places = Place.Resolve(places, projects);
        _places = Places.ToDictionary(x => (x.Kind, x.Name));

        var contents = Places.Select(x => (x.Name, Content: Follow(x))).ToList();
        _placesOf = contents.SelectMany(x => x.Content.Builds.Select(b => (Build: b, x.Name))).ToLookup(x => x.Build, x => x.Name);
        _placesOfContainer = contents.SelectMany(x => x.Content.Containers.Keys.Select(c => (Container: c, x.Name))).ToLookup(x => x.Container, x => x.Name);
        _having = FindHaving();
        _around = Places.Where(x => x.Kind == ItemKind.Vm).Select(x => x.Name).Except(Places.Where(x => x.Kind != ItemKind.Vm).Select(x => x.Name), StringComparer.Ordinal).ToDictionary(x => x, x => _having.GetValueOrDefault(x) ?? [], StringComparer.Ordinal);
        Unchecked = [.. contents.SelectMany(x => x.Content.Unchecked.Values.Select(t => new UncheckedItem(x.Name, t)))];
    }

    public IReadOnlyList<Place> Places { get; }

    /// <summary>The VMs, bundles, containers and applications that were linked, and the containers of the bundles, that have no SBOM.</summary>
    public IReadOnlyList<UncheckedItem> Unchecked { get; }

    /// <summary>The environments, clusters and VMs that use a build, directly or through what contains it.</summary>
    public IEnumerable<string> GetPlaces(HubProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return _placesOf[project.Uuid];
    }

    /// <summary>Leaves out the VMs that are in one of the others, because what runs on them is counted there. A reader would take them for more environments.</summary>
    /// <param name="names">Names of environments, clusters and VMs.</param>
    public IReadOnlyList<string> LeaveOutVms(IEnumerable<string> names)
    {
        List<string> all = [.. names.Distinct(StringComparer.Ordinal)];
        return _around.Count == 0 ? all : [.. all.Where(x => !_around.TryGetValue(x, out var around) || !all.Exists(around.Contains))];
    }

    /// <summary>Whether it is the name of a VM that something runs on, and of nothing else.</summary>
    public bool IsVm(string name) => _around.ContainsKey(name);

    /// <summary>The environments and clusters that all need an exception, so that a build is covered in a place. An exception is about a whole server, so for a VM and what runs on it, these are all the environments that have the VM.</summary>
    /// <remarks>What is on a cluster needs an exception for the cluster too, and so does a VM there. Only a VM that is nowhere needs one for itself.</remarks>
    /// <param name="project">The build.</param>
    /// <param name="place">One that uses it.</param>
    public IReadOnlySet<string> FindNeeded(HubProject project, string place)
    {
        ArgumentNullException.ThrowIfNull(project);

        if (_around.TryGetValue(place, out var around))
        {
            return around.Count == 0 ? new HashSet<string>(StringComparer.Ordinal) { place } : around;
        }

        var vms = _placesOf[project.Uuid].Where(IsVm).Concat(project.IsVm ? [EnvironmentTags.Normalize(project.Name)] : []);
        return vms.Select(x => _having.GetValueOrDefault(x)).OfType<HashSet<string>>()
            .Where(x => x.Contains(place))
            .SelectMany(x => x.Where(e => _places.ContainsKey((ItemKind.Environment, e))))
            .Append(place)
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The VMs in an environment or on its cluster that something runs on.</summary>
    public IEnumerable<string> GetVms(string name) => _around.Where(x => x.Value.Contains(name)).Select(x => x.Key);

    /// <summary>The same for a container, also when it has no SBOM.</summary>
    public IEnumerable<string> GetPlaces(ContainerReference container)
    {
        ArgumentNullException.ThrowIfNull(container);
        return _placesOfContainer[BundleLinks.GetKey(container.Name, container.Version)];
    }

    /// <summary>The names and versions of the devices from before Vardhall knew VMs, when there is no application with the same ones.</summary>
    public IReadOnlySet<(string Name, string? Version)> OldDevices { get; }

    /// <summary>The build of a VM. Null when the hub knows none.</summary>
    /// <param name="target">With a version, it is about that device until the VM has an SBOM of its own. Another version could have other findings.</param>
    public HubProject? FindVm(LinkTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var newest = _vms.GetValueOrDefault(EnvironmentTags.Normalize(target.Name));
        return string.IsNullOrEmpty(target.Version) || (newest is { Version: null, LastImport: not null }) ? newest : _devices.GetValueOrDefault(BundleLinks.GetKey(target.Name, target.Version));
    }

    /// <summary>What a link leads to now.</summary>
    /// <remarks>Before Vardhall knew VMs, a device was an application with a version. The name alone never says that it was one.</remarks>
    public LinkTarget Resolve(Place place, LinkTarget target)
    {
        ArgumentNullException.ThrowIfNull(place);
        ArgumentNullException.ThrowIfNull(target);

        // Nothing linked a VM to a VM, and following such a link could go in circles
        if ((target.Kind != ItemKind.Application) || (place.Kind == ItemKind.Vm))
        {
            return target;
        }

        var (key, device) = (BundleLinks.GetKey(target.Name, target.Version), LinkTarget.CreateDevice(target));
        // Dependency-Track deletes the device some time after the first SBOM of the VM, and the link to it stays
        return OldDevices.Contains(key) || (!_applications.Contains(key) && place.Links.Any(x => x.Target.Key == device.Key)) ? device : target;
    }

    /// <summary>What the links of a place lead to now.</summary>
    public IEnumerable<LinkTarget> GetTargets(Place place)
    {
        ArgumentNullException.ThrowIfNull(place);
        return place.Links.Select(x => Resolve(place, x.Target));
    }

    /// <summary>The environments and clusters that have a VM.</summary>
    /// <param name="name">Its name in small letters.</param>
    public IEnumerable<Place> GetPlacesOfVm(string name) => Places.Where(x => GetTargets(x).Any(t => (t.Kind == ItemKind.Vm) && (EnvironmentTags.Normalize(t.Name) == name)));

    /// <summary>Everything that runs in a place, with what its cluster shares, and what runs on the VMs of both.</summary>
    public PlaceContent Follow(Place place)
    {
        var content = FollowOwn(place);
        AddVmPlaces(content, place);
        // One level only, because a cluster is on no other cluster
        foreach (var cluster in place.Links.Where(x => x.Target.Kind == ItemKind.Cluster).Select(x => EnvironmentTags.Normalize(x.Target.Name)))
        {
            AddClusters(content, cluster);
            if (_places.TryGetValue((ItemKind.Cluster, cluster), out var shared))
            {
                Add(content, shared);
                AddVmPlaces(content, shared);
            }
        }

        return content;
    }

    /// <summary>What the links of a place itself lead to. What runs on its cluster and its VMs has its own links.</summary>
    public PlaceContent FollowOwn(Place place)
    {
        ArgumentNullException.ThrowIfNull(place);

        var content = new PlaceContent();
        Add(content, place);
        return content;
    }

    private Dictionary<string, HashSet<string>> FindHaving()
    {
        var having = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var place in Places.Where(x => x.Kind != ItemKind.Vm))
        {
            var clusters = place.Links.Where(x => x.Target.Kind == ItemKind.Cluster).Select(x => _places.GetValueOrDefault((ItemKind.Cluster, EnvironmentTags.Normalize(x.Target.Name)))).OfType<Place>();
            foreach (var vm in clusters.Prepend(place).SelectMany(GetTargets).Where(x => x.Kind == ItemKind.Vm).Select(x => EnvironmentTags.Normalize(x.Name)))
            {
                if (!having.TryGetValue(vm, out var names))
                {
                    having.Add(vm, names = new(StringComparer.Ordinal));
                }

                names.Add(place.Name);
            }
        }

        return having;
    }

    private void AddVmPlaces(PlaceContent content, Place place)
    {
        foreach (var vm in GetTargets(place).Where(x => x.Kind == ItemKind.Vm))
        {
            if (_places.TryGetValue((ItemKind.Vm, EnvironmentTags.Normalize(vm.Name)), out var shared))
            {
                Add(content, shared);
            }
        }
    }

    private void Add(PlaceContent content, Place place)
    {
        if (place.Kind == ItemKind.Cluster)
        {
            AddClusters(content, place.Name);
        }

        if (place.Kind == ItemKind.Vm)
        {
            AddVm(content, new LinkTarget(place.Kind, place.Name, null));
        }

        foreach (var target in GetTargets(place))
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
                case ItemKind.Vm:
                    AddVm(content, target);
                    break;
                default:
                    break;
            }
        }
    }

    private void AddClusters(PlaceContent content, string name) => content.Builds.UnionWith(_clusters[name].Select(x => x.Uuid));

    private void AddVm(PlaceContent content, LinkTarget target) => AddUnlessKnown(content, target, FindVm(target) is { } vm ? [vm] : []);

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
