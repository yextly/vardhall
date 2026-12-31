using Yextly.Vardhall.Collector;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Views;

/// <summary>What is inside an item, and what leads to it.</summary>
/// <remarks>A bundle that nobody linked counts as running in an environment when all its containers do, and nobody linked another version of it.</remarks>
internal sealed class ItemView
{
    private readonly Snapshot _snapshot;
    private readonly List<HubProject> _clusters;
    private readonly List<string> _otherClusters;
    private readonly List<Item> _known;
    private readonly ILookup<(ItemKind Kind, (string Name, string? Version) Key), Item> _builds;
    private readonly ILookup<Guid, Bundle> _bundles;
    private readonly Dictionary<(ItemKind Kind, string Name), Place> _places = [];
    private readonly Lazy<ILookup<string, Item>> _holders;

    public ItemView(Snapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        _snapshot = snapshot;
        // It has one version at a time
        _clusters = [.. snapshot.Projects.Where(x => x.IsCluster).GroupBy(x => x.Name, StringComparer.Ordinal).Select(x => x.OrderByDescending(p => p.IsLatest).ThenByDescending(p => p.LastImport).First())];
        var linked = snapshot.Usage.Places.SelectMany(snapshot.Usage.GetTargets).ToList();
        var clusterNames = _clusters.Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // As an environment names it, because the hub keeps the name of the cluster itself in small letters
        _otherClusters = [.. linked.Where(x => x.Kind == ItemKind.Cluster).Select(x => x.Name)
            .Concat(snapshot.Usage.Places.Where(x => x.Kind == ItemKind.Cluster).Select(x => x.Name))
            .Where(x => !clusterNames.Contains(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        _bundles = snapshot.Bundles.ToLookup(x => x.Project.Uuid);

        List<Item> listed = [.. snapshot.Bundles.SelectMany(x => x.Containers)
            .SelectMany(x => x.Value.Select(CreateItem).Prepend(CreateItem(x.Key)))
            .Concat(linked.Where(x => x.Kind != ItemKind.Cluster).Select(CreateItem))
            .Concat(snapshot.Usage.Places.Where(x => x.Kind == ItemKind.Vm).Select(x => new Item(x.Kind, x.Name, null, null)))
            .Concat(snapshot.Contents.SelectMany(x => x.Applications.Select(CreateItem).Prepend(CreateItem(x.Container))))
            .DistinctBy(x => x.Key)];
        var containers = listed.Where(x => x.Kind == ItemKind.Container).Select(x => x.Key).ToHashSet();
        // After a failed upload the hub does not know what a build is, but a bundle or an environment can
        _known = [.. snapshot.Projects.Where(x => !x.IsCluster && !x.IsVm)
            .Select(x => new Item(x.IsEmpty && containers.Contains((ItemKind.Container, BundleLinks.GetKey(x.Name, x.Version))) ? ItemKind.Container : x.Kind, x.Name, x.Version, x)),
            // It has one SBOM
            .. snapshot.Projects.Where(x => x.IsVm).GroupBy(x => x.ProductKey).Select(x => snapshot.GetNewest(x.First()) ?? x.OrderBy(p => p.Version != null).First()).Select(x => new Item(ItemKind.Vm, x.Name, null, x))];
        var keys = _known.Select(x => x.Key).ToHashSet();
        _builds = _known.Concat(listed.Where(x => !keys.Contains(x.Key))).ToLookup(x => x.Key);

        // By the exact path, because two names can differ only in their case
        _holders = new(() => Enum.GetValues<ItemKind>().SelectMany(GetAll)
            .SelectMany(x => GetContent(x).Select(c => (c.Path, Holder: x)))
            .ToLookup(x => x.Path, x => x.Holder, StringComparer.Ordinal));
    }

    /// <param name="path">One item, or a folder.</param>
    /// <param name="holders">Whether to show what leads to it.</param>
    /// <returns>Null for the list, with the reason, when there is nothing with this path.</returns>
    /// <exception cref="CollectionException">A folder has nothing that leads to it.</exception>
    public (ItemList? List, string Reason) Find(ItemPath path, bool holders)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (path.IsFolder)
        {
            if (holders)
            {
                throw new CollectionException($"{path} is a folder. Only one item can be asked for what leads to it.");
            }

            var inside = FindInside(path);
            return inside.Count > 0
                ? (new ItemList { Items = [.. inside.Select(x => CreateEntry(x, []) with { Time = GetTime(x) })] }, "")
                : (null, $"There is nothing in {path}.");
        }

        var found = FindExact(path);
        return found.Count == 0
            ? (null, Explain(path))
            : (new ItemList { Items = [.. Sort(found).Select(x => CreateTree([x], holders ? GetHolders : GetContent) with { Time = GetTime(x) })] }, "");
    }

    /// <summary>The same items as <see cref="Find"/>, for a command that does something with them.</summary>
    /// <returns>With the reason when there is none.</returns>
    public (IReadOnlyList<(string Path, string Name, HubProject? Project)> Items, string Reason) Select(ItemPath path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (path.IsFolder)
        {
            var inside = FindInside(path);
            return (Describe(inside), inside.Count > 0 ? "" : $"There is nothing in {path}.");
        }

        var found = FindExact(path);
        return (Describe(found), found.Count > 0 ? "" : Explain(path));

        static IReadOnlyList<(string, string, HubProject?)> Describe(List<Item> items) => [.. items.Select(x => (x.Path, x.Name, x.Project))];
    }

    private List<Item> FindInside(ItemPath path)
    {
        var start = path.ToString();
        return [.. Sort(GetAll(path.Kind).Where(x => x.Path.StartsWith(start, StringComparison.OrdinalIgnoreCase)))];
    }

    private List<Item> FindExact(ItemPath path)
    {
        var found = GetAll(path.Kind).Where(x => x.HasName(path.Name) && (x.Version == path.Version)).ToList();
        // Two can have names that differ only in their case
        var exact = found.Where(x => x.Name == path.Name).ToList();
        return exact.Count > 0 ? exact : found;
    }

    private string Explain(ItemPath path)
    {
        // The end of its name was read as the version
        var versions = path.Version == null ? [] : Sort(GetAll(path.Kind).Where(x => x.HasName($"{path.Name}/{path.Version}"))).ToList();
        if (versions.Count > 0)
        {
            var example = versions.Find(x => !string.IsNullOrEmpty(x.Version));
            return $"{path} has no version. Write {ItemPath.CreateFolder(path.Kind, versions[0].Name)} for all its versions{(example == null ? "" : $", or add one, as in {example.Path}")}.";
        }

        var similar = Enum.GetValues<ItemKind>().Where(x => x != path.Kind).SelectMany(GetAll).FirstOrDefault(x => x.HasName(path.Name) && (x.Version == path.Version));
        return similar != null ? $"Nothing has the path {path}, but there is {similar.Path}."
            : (path.Version != null) && GetAll(path.Kind).Any(x => x.HasName(path.Name)) ? $"Nothing has the path {path}. {ItemPath.CreateFolder(path.Kind, path.Name)} has the other versions."
            : $"Nothing has the path {path}. {ItemPath.CreateFolder(path.Kind, "")} has all of this kind.";
    }

    private IEnumerable<Item> GetAll(ItemKind kind) => kind switch
    {
        ItemKind.Environment => _snapshot.Usage.Places.Where(x => x.Kind == ItemKind.Environment).Select(x => new Item(ItemKind.Environment, x.Name, null, null)),
        ItemKind.Cluster => _clusters.Select(CreateCluster).Concat(_otherClusters.Select(CreateCluster)),
        _ => _builds.Where(x => x.Key.Kind == kind).SelectMany(x => x),
    };

    private IReadOnlyList<Item> GetContent(Item item) => item.Kind switch
    {
        ItemKind.Environment or ItemKind.Cluster or ItemKind.Vm => GetPlace(item.Kind, item.Name).Content,
        ItemKind.Bundle => item.Project == null ? [] : [.. _bundles[item.Project.Uuid].SelectMany(x => x.Containers.Keys).SelectMany(x => _builds[CreateItem(x).Key]).DistinctBy(x => x.Path)],
        ItemKind.Container => [.. _snapshot.Links.GetApplications(item.Name, item.Version).SelectMany(x => _builds[CreateItem(x).Key]).DistinctBy(x => x.Path)],
        _ => [],
    };

    private IReadOnlyList<Item> GetHolders(Item item) => [.. _holders.Value[item.Path]];

    /// <remarks>An environment has clusters and VMs, a cluster has VMs, and a VM has none of them. So this ends, whatever the links say.</remarks>
    private Place GetPlace(ItemKind kind, string name)
    {
        var key = (kind, EnvironmentTags.Normalize(name));
        if (_places.TryGetValue(key, out var known))
        {
            return known;
        }

        var links = _snapshot.Usage.Places.Where(x => (x.Kind, x.Name) == key).SelectMany(_snapshot.Usage.GetTargets).ToLookup(x => x.Kind);
        List<Item> Find(ItemKind kind) => [.. links[kind].SelectMany(x => _builds[CreateItem(x).Key]).DistinctBy(x => x.Path)];
        var linkedBundles = Find(ItemKind.Bundle);
        var containers = Find(ItemKind.Container);

        var on = links[ItemKind.Cluster].Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<Item> clusters = kind == ItemKind.Environment ? [.. GetAll(ItemKind.Cluster).Where(x => on.Contains(x.Name))] : [];
        // Each place can have its own device from before, until the VM has an SBOM
        List<Item> vms = kind == ItemKind.Vm ? [] : [.. links[ItemKind.Vm].SelectMany(x => _builds[CreateItem(x).Key].Select(i => i with { Project = _snapshot.Usage.FindVm(x) })).DistinctBy(x => x.Path)];
        var shared = clusters.Select(x => GetPlace(ItemKind.Cluster, x.Name)).Concat(vms.Select(x => GetPlace(ItemKind.Vm, x.Name))).ToList();
        var below = shared.SelectMany(x => x.Below).ToHashSet(StringComparer.Ordinal);
        var running = containers.Concat(linkedBundles.SelectMany(GetContent)).Select(x => x.Key).Concat(shared.SelectMany(x => x.Containers)).ToHashSet();
        var linkedNames = linkedBundles.Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<Item> bundles = [.. linkedBundles, .. _snapshot.Bundles
            .Where(x => !linkedNames.Contains(x.Project.Name) && x.Project.IsActive && (x.Containers.Count > 0) && x.Containers.Keys.All(c => running.Contains(CreateItem(c).Key)))
            .Select(x => new Item(ItemKind.Bundle, x.Project.Name, x.Project.Version, x.Project))
            .Where(x => !below.Contains(x.Path))];

        var delivered = bundles.SelectMany(GetContent).Select(x => x.Key).Concat(shared.SelectMany(x => x.Containers)).ToHashSet();
        var shipped = running.SelectMany(x => _builds[x]).SelectMany(GetContent).Select(x => x.Key).ToHashSet();

        List<Item> content =
            [
                .. clusters,
                .. vms.Where(x => !below.Contains(x.Path)),
                .. bundles,
                .. containers.Where(x => !delivered.Contains(x.Key)),
                .. Find(ItemKind.Application).Where(x => !shipped.Contains(x.Key) && !below.Contains(x.Path)),
            ];
        below.UnionWith(content.Select(x => x.Path));
        return _places[key] = new Place(content, running, below);
    }

    /// <param name="way">The item, and what leads to it here, the nearest one first.</param>
    /// <param name="getNext">What comes below an item.</param>
    private ItemEntry CreateTree(IReadOnlyList<Item> way, Func<Item, IReadOnlyList<Item>> getNext) =>
        CreateEntry(way[0], [.. Sort(getNext(way[0])).Select(x => CreateTree([x, .. way], getNext) with { Time = way.Select(w => GetTime(w, x)).FirstOrDefault(t => t != null) })]);

    /// <summary>The time of a build itself.</summary>
    private ItemTime? GetTime(Item item) =>
        (item.Project is { IsActive: true } project) && (_snapshot.Expiry?.Find(project) is { } end) ? new ItemTime(end.EndsAt, end.State == EndState.Over, end.Time is { IsAskedFor: true } time ? time.RenewedAt : null, end.Time is { IsAskedFor: true } ? end.Time.RenewedBy : null) : null;

    /// <summary>The time of the report that one runs in the other.</summary>
    private ItemTime? GetTime(Item one, Item other)
    {
        // An environment has clusters and VMs, a cluster has VMs, and all of them have builds
        var (place, target) = one.Kind < other.Kind ? (one, other) : (other, one);
        return !ItemPath.HasVersions(place.Kind) && (_snapshot.Expiry?.Find(EnvironmentTags.Normalize(place.Name), new LinkTarget(target.Kind, target.Name, target.Version)) is { } end) && (end.Place.Kind == place.Kind)
            ? new ItemTime(end.EndsAt, end.State == EndState.Over, end.Link.IsAskedFor ? end.Link.RenewedAt : null, end.Link.IsAskedFor ? end.Link.RenewedBy : null)
            : null;
    }

    private ItemEntry CreateEntry(Item item, IReadOnlyList<ItemEntry> items)
    {
        var notes = new List<ItemNote>();
        if (item.Kind != ItemKind.Environment)
        {
            if ((item.Project == null) || !Snapshot.HasSbom(item.Project))
            {
                notes.Add(ItemNote.NoSbom);
            }

            if (item.Project?.IsActive == false)
            {
                notes.Add(ItemNote.Inactive);
            }

            if ((item.Project != null) && _snapshot.IsRetired(item.Project))
            {
                notes.Add(ItemNote.Retired);
            }

            if ((item.Kind == ItemKind.Container) && _snapshot.Links.IsLinkMissing(new ContainerReference { Name = item.Name, Version = item.Version ?? "" }))
            {
                notes.Add(ItemNote.ApplicationsNotKnown);
            }

            if (ItemPath.HasVersions(item.Kind) && string.IsNullOrEmpty(item.Version))
            {
                notes.Add(ItemNote.NoVersion);
            }
        }

        return new ItemEntry { Path = item.Path, Notes = notes, Items = items };
    }

    private static IEnumerable<Item> Sort(IEnumerable<Item> items) =>
        items.OrderBy(x => x.Kind).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Version, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Path, StringComparer.Ordinal);

    private static Item CreateCluster(string name) => new(ItemKind.Cluster, name, null, null);

    // A link to an old device has its version, and the path of the VM has none
    private static Item CreateItem(LinkTarget target) => new(target.Kind, target.Name, target.Kind == ItemKind.Vm ? null : target.Version, null);

    private static Item CreateCluster(HubProject project) => new(ItemKind.Cluster, project.Name, null, project);

    private static Item CreateItem(ContainerReference container) => new(ItemKind.Container, container.Name, container.Version, null);

    private static Item CreateItem(ApplicationReference application) => new(ItemKind.Application, application.Name, application.Version, null);

    /// <param name="Content">What is directly in it.</param>
    /// <param name="Containers">Everything that runs there, also inside of a bundle, a cluster or a VM.</param>
    /// <param name="Below">The paths of what is directly in it, or in a cluster or a VM of it.</param>
    private sealed record Place(IReadOnlyList<Item> Content, IReadOnlySet<(ItemKind Kind, (string Name, string? Version) Key)> Containers, IReadOnlySet<string> Below);

    /// <param name="Kind">What it is.</param>
    /// <param name="Name">Its name.</param>
    /// <param name="Version">Null for what has none.</param>
    /// <param name="Project">Null for an environment, and for what is only listed somewhere.</param>
    private sealed record Item(ItemKind Kind, string Name, string? Version, HubProject? Project)
    {
        public (ItemKind Kind, (string Name, string? Version) Key) Key => new LinkTarget(Kind, Name, Version).Key;

        public string Path => ItemPath.Create(Kind, Name, Version).ToString();

        public bool HasName(string name) => Name.Equals(name, StringComparison.OrdinalIgnoreCase);
    }
}
