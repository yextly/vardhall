using Yextly.Vardhall.Collector;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Reading;

namespace Yextly.Vardhall.Hub.Views;

/// <summary>What is inside an item, and what leads to it.</summary>
/// <remarks>An environment lists containers. A bundle counts as running there when all its containers do, because nothing names it.</remarks>
internal sealed class ItemView
{
    private readonly Snapshot _snapshot;
    private readonly List<HubProject> _clusters;
    private readonly HashSet<string> _clusterNames;
    private readonly List<Item> _known;
    private readonly ILookup<(ItemKind Kind, (string Name, string? Version) Key), Item> _builds;
    private readonly ILookup<Guid, Bundle> _bundles;
    private readonly Dictionary<string, Place> _places = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lazy<ILookup<string, Item>> _holders;

    public ItemView(Snapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        _snapshot = snapshot;
        // It has one version at a time
        _clusters = [.. snapshot.Projects.Where(x => x.IsCluster).GroupBy(x => x.Name, StringComparer.Ordinal).Select(x => x.OrderByDescending(p => p.IsLatest).ThenByDescending(p => p.LastImport).First())];
        // The tag of a cluster is the same as the one of an environment, so only its SBOM says what it is
        _clusterNames = _clusters.Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _bundles = snapshot.Bundles.ToLookup(x => x.Project.Uuid);

        List<Item> listed = [.. snapshot.Bundles.SelectMany(x => x.Containers)
            .SelectMany(x => x.Value.Select(CreateItem).Prepend(CreateItem(x.Key)))
            .Concat(snapshot.UncheckedContainers.Select(x => CreateItem(x.Container)))
            .Concat(snapshot.Contents.SelectMany(x => x.Applications.Select(CreateItem).Prepend(CreateItem(x.Container))))
            .DistinctBy(x => x.Key)];
        var containers = listed.Where(x => x.Kind == ItemKind.Container).Select(x => x.Key).ToHashSet();
        // After a failed upload the hub does not know what a build is, but a bundle or an environment can
        _known = [.. snapshot.Projects.Where(x => !x.IsCluster)
            .Select(x => new Item(x.IsEmpty && containers.Contains((ItemKind.Container, BundleLinks.GetKey(x.Name, x.Version))) ? ItemKind.Container : GetKind(x), x.Name, x.Version, x))];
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

            var start = path.ToString();
            List<Item> inside = [.. Sort(GetAll(path.Kind).Where(x => x.Path.StartsWith(start, StringComparison.OrdinalIgnoreCase)))];
            return inside.Count > 0
                ? (new ItemList { Items = [.. inside.Select(x => CreateEntry(x, []))] }, "")
                : (null, $"There is nothing in {path}.");
        }

        var found = GetAll(path.Kind).Where(x => x.HasName(path.Name) && (x.Version == path.Version)).ToList();
        // Two can have names that differ only in their case
        var exact = found.Where(x => x.Name == path.Name).ToList();
        return found.Count == 0
            ? (null, Explain(path))
            : (new ItemList { Items = [.. Sort(exact.Count > 0 ? exact : found).Select(x => CreateTree(x, holders ? GetHolders : GetContent))] }, "");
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
        ItemKind.Environment => _snapshot.Environments.Where(x => !_clusterNames.Contains(x)).Select(x => new Item(ItemKind.Environment, x, null, null)),
        ItemKind.Cluster => _clusters.Select(CreateCluster),
        _ => _builds.Where(x => x.Key.Kind == kind).SelectMany(x => x),
    };

    private IReadOnlyList<Item> GetContent(Item item) => item.Kind switch
    {
        ItemKind.Environment => GetPlace(item.Name).Content,
        ItemKind.Cluster => GetPlace(item.Name).Content,
        ItemKind.Bundle => item.Project == null ? [] : [.. _bundles[item.Project.Uuid].SelectMany(x => x.Containers.Keys).SelectMany(x => _builds[CreateItem(x).Key]).DistinctBy(x => x.Path)],
        ItemKind.Container => [.. _snapshot.Links.GetApplications(item.Name, item.Version).SelectMany(x => _builds[CreateItem(x).Key]).DistinctBy(x => x.Path)],
        _ => [],
    };

    private IReadOnlyList<Item> GetHolders(Item item) => [.. _holders.Value[item.Path]];

    private Place GetPlace(string name)
    {
        if (_places.TryGetValue(name, out var known))
        {
            return known;
        }

        List<Item> used = [.. _known.Where(x => _snapshot.IsUsedIn(x.Project!, name))];
        List<Item> containers = [.. used.Where(x => x.Kind == ItemKind.Container)
            .Concat(_snapshot.UncheckedContainers.Where(x => x.Environment.Equals(name, StringComparison.OrdinalIgnoreCase)).SelectMany(x => _builds[CreateItem(x.Container).Key]))
            .DistinctBy(x => x.Path)];

        // A cluster has the tag of each environment on it, and its own. After an update of Kubernetes, only the entry of the earlier release has them until somebody marks it again
        var usedClusters = _snapshot.Projects.Where(x => x.IsCluster && _snapshot.IsUsedIn(x, name)).Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
        List<HubProject> clusters = _clusterNames.Contains(name) ? [] : [.. _clusters.Where(x => usedClusters.Contains(x.Name))];
        var shared = clusters.Select(x => GetPlace(x.Name)).ToList();
        // What runs in the cluster can have only its tag
        var running = containers.Select(x => x.Key).Concat(shared.SelectMany(x => x.Containers)).ToHashSet();
        List<Item> bundles = [.. _snapshot.Bundles
            .Where(x => x.Project.IsActive && (x.Containers.Count > 0) && x.Containers.Keys.All(c => running.Contains(CreateItem(c).Key)))
            .Select(x => new Item(ItemKind.Bundle, x.Project.Name, x.Project.Version, x.Project))
            .Where(x => !shared.Exists(s => s.Content.Contains(x)))];

        var delivered = bundles.SelectMany(GetContent).Select(x => x.Key).Concat(shared.SelectMany(x => x.Containers)).ToHashSet();
        // Without its bundle, nothing says which container ships it
        var shipped = running.SelectMany(x => _builds[x]).SelectMany(GetContent).Select(x => x.Key).ToHashSet();

        return _places[name] = new Place(
            [
                .. clusters.Select(CreateCluster),
                .. bundles,
                .. containers.Where(x => !delivered.Contains(x.Key)),
                .. used.Where(x => (x.Kind == ItemKind.Application) && !shipped.Contains(x.Key) && !shared.Exists(s => s.Content.Contains(x))),
            ],
            running);
    }

    private ItemEntry CreateTree(Item item, Func<Item, IReadOnlyList<Item>> getNext) => CreateEntry(item, [.. Sort(getNext(item)).Select(x => CreateTree(x, getNext))]);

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

    private static ItemKind GetKind(HubProject project) => project.IsBundle ? ItemKind.Bundle : project.IsContainer ? ItemKind.Container : ItemKind.Application;

    private static Item CreateCluster(HubProject project) => new(ItemKind.Cluster, project.Name, null, project);

    private static Item CreateItem(ContainerReference container) => new(ItemKind.Container, container.Name, container.Version, null);

    private static Item CreateItem(ApplicationReference application) => new(ItemKind.Application, application.Name, application.Version, null);

    /// <param name="Content">What is directly in it.</param>
    /// <param name="Containers">Everything that runs there, also inside of a bundle or a cluster.</param>
    private sealed record Place(IReadOnlyList<Item> Content, IReadOnlySet<(ItemKind Kind, (string Name, string? Version) Key)> Containers);

    /// <param name="Kind">What it is.</param>
    /// <param name="Name">Its name.</param>
    /// <param name="Version">Null for what has none.</param>
    /// <param name="Project">Null for an environment, and for what is only listed somewhere.</param>
    private sealed record Item(ItemKind Kind, string Name, string? Version, HubProject? Project)
    {
        public (ItemKind Kind, (string Name, string? Version) Key) Key => (Kind, BundleLinks.GetKey(Name, Version));

        public string Path => ItemPath.Create(Kind, Name, Version).ToString();

        public bool HasName(string name) => Name.Equals(name, StringComparison.OrdinalIgnoreCase);
    }
}
