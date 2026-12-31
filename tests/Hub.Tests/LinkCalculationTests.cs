using Yextly.Vardhall.Collector;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Expiry;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.Reading;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>What a call changes in one place, and what follows from the links for each build.</summary>
public sealed class LinkCalculationTests
{
    private const string Shop = "registry.example.com/web/shop";
    private const string Ingress = "registry.example.com/base/ingress";

    private static readonly DateTimeOffset _now = new(2026, 1, 31, 22, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ANewVersionOfABundleReplacesTheOldOne()
    {
        var old = Link(null, Bundle("contoso-suite", "7.0"), Bundle("contoso-tools", "2.0"), Container(Shop, "1")).Place;

        var change = Link(old, Bundle("Contoso-Suite", "7.1"));

        Assert.Equal(["bundles/contoso-suite/7.0"], change.Removed.Select(x => x.Path));
        Assert.Equal(["bundles/Contoso-Suite/7.1", "bundles/contoso-tools/2.0", $"containers/{Shop}/1"], GetPaths(change.Place));
    }

    [Fact]
    public void AnEnvironmentIsOnOneClusterAndCanHaveTwoVersionsOfAContainer()
    {
        var old = Link(null, Cluster("one"), Container(Shop, "1"), Application("cart", "1")).Place;

        var change = Link(old, Cluster("two"), Container(Shop, "2"), Application("cart", "2"));

        Assert.Equal(["clusters/one"], change.Removed.Select(x => x.Path));
        Assert.Equal(["applications/cart/1", "applications/cart/2", "clusters/two", $"containers/{Shop}/1", $"containers/{Shop}/2"], GetPaths(change.Place));
    }

    [Theory]
    [InlineData(true, new[] { "bundles/suite/1", "containers/registry.example.com/web/shop/2" })]
    [InlineData(false, new[] { "bundles/suite/1", "containers/registry.example.com/base/ingress/1", "containers/registry.example.com/web/shop/2" })]
    public void OnlyACompleteListTakesContainersAway(bool isComplete, string[] expected)
    {
        var old = Link(null, Bundle("suite", "1"), Container(Shop, "2"), Container(Ingress, "1")).Place;

        Assert.Equal(expected, GetPaths(LinkFile(old, _now, isComplete, (Shop, "2")).Place));
    }

    [Fact]
    public void AListTakesNothingAwayThatWasReportedAfterIt()
    {
        var first = PlaceEditor.Link(null, ItemKind.Environment, "test", [Container(Ingress, "1"), Cluster("old")], null, TimeSpan.FromDays(30), _now.AddHours(-9), "Key a").Place;
        var old = Link(first, Container(Shop, "2"), Cluster("new")).Place;
        var file = new EnvironmentSbom { Name = "test", Cluster = "old", Timestamp = _now.AddHours(-7), IsComplete = true, Containers = new HashSet<ContainerReference> { new() { Name = Shop, Version = "1" } } };

        var change = PlaceEditor.Link(old, ItemKind.Environment, "test", [Container(Shop, "1"), Cluster("old")], file, TimeSpan.FromDays(30), _now, "Key a");

        Assert.Equal(["clusters/new", $"containers/{Shop}/1", $"containers/{Shop}/2"], GetPaths(change.Place));
        Assert.Equal([$"containers/{Ingress}/1"], change.Removed.Select(x => x.Path));
        Assert.Equal(["clusters/new", $"containers/{Shop}/2"], change.Newer.Select(x => x.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AListWithoutAClusterSaysNothingAboutIt()
    {
        var old = Link(null, Container(Shop, "1"), Cluster("one")).Place;

        var change = LinkFile(old, _now.AddMinutes(-1), true, (Shop, "1"));

        Assert.Empty(change.Newer);
        Assert.Contains("clusters/one", GetPaths(change.Place));
    }

    [Fact]
    public void AListWithAGapDoesNotMakeAPlaceLookNewer()
    {
        var first = LinkFile(null, _now, false, (Shop, "1")).Place!;
        Assert.Null(Assert.Single(first.Links).DataFrom);
        Assert.Equal(_now, Assert.Single(LinkFile(first, _now, true, (Shop, "1")).Place!.Links).DataFrom);

        var old = PlaceEditor.Link(null, ItemKind.Environment, "test", [Container(Shop, "1")], null, TimeSpan.FromDays(30), _now.AddDays(-9), "Key a").Place;
        Assert.Equal([_now.AddDays(-9), _now], LinkFile(old, _now, false, (Shop, "1"), (Shop, "2")).Place!.Links.Select(x => x.DataFrom!.Value).Order());
    }

    [Theory]
    [InlineData(-61, "the last one is newer")]
    [InlineData(61, "from the future")]
    public void AListThatIsTooOldOrTooNewDoesNotCount(int minutes, string expected)
    {
        var old = LinkFile(null, _now, true, (Shop, "1")).Place;

        Assert.Contains(expected, Assert.Throws<CollectionException>(() => LinkFile(old, _now.AddMinutes(minutes), true, (Shop, "2"))).Message, StringComparison.Ordinal);
        // The same one again is fine
        Assert.Single(LinkFile(old, _now, true, (Shop, "1")).Kept);
        Assert.Throws<CollectionException>(() => LinkFile(old, _now, true));
    }

    [Fact]
    public void ANewReportStartsTheTimeAgainForWhatItNamesOnly()
    {
        var old = Link(null, Bundle("suite", "1"), Container(Shop, "1")).Place;

        var place = PlaceEditor.Link(old, ItemKind.Environment, "test", [Bundle("suite", "1")], null, TimeSpan.FromDays(30), _now.AddDays(10), "Key b").Place!;

        var links = place.Links.ToDictionary(x => x.Target.Kind);
        Assert.Equal((_now.AddDays(10), "Key b", _now.AddDays(40)), (links[ItemKind.Bundle].DataFrom, links[ItemKind.Bundle].RenewedBy, links[ItemKind.Bundle].EndsAt));
        Assert.Equal((_now, "Key a", _now.AddDays(30)), (links[ItemKind.Container].DataFrom, links[ItemKind.Container].RenewedBy, links[ItemKind.Container].EndsAt));
    }

    [Fact]
    public void WithoutLinksAPlaceIsGone()
    {
        var old = Link(null, Container(Shop, "1"), Container(Shop, "2")).Place;

        var change = PlaceEditor.Unlink(old, [Container(Shop.ToUpperInvariant(), "1"), Container(Shop, "3")]);
        Assert.Equal([$"containers/{Shop}/2"], GetPaths(change.Place));
        Assert.Equal([$"containers/{Shop}/3"], change.NotLinked.Select(x => x.Path));

        Assert.Null(PlaceEditor.Unlink(change.Place, [Container(Shop, "2")]).Place);
        Assert.Null(PlaceEditor.Unlink(null, [Container(Shop, "2")]).Place);
    }

    [Fact]
    public void ALinkedBundleIsInUseWithEverythingInside()
    {
        var bundle = Build("suite", "1") with { IsBundle = true };
        var (shop, cart, other) = (Image(Shop, "1"), Build("cart", "1"), Build("cart", "2"));
        var inventory = new InventoryAnswer([bundle, shop, cart, other], [CreateBundle(bundle, (Shop, "1", [("cart", "1"), ("reports", "1")]), (Ingress, "1", []))]);

        var snapshot = Create(inventory, Link(null, Bundle("Suite", "1")).Place!);

        Assert.Equal([bundle.Uuid, shop.Uuid, cart.Uuid], snapshot.Projects.Where(snapshot.IsInUse).Select(x => x.Uuid));
        Assert.Equal([$"containers/{Ingress}/1"], snapshot.UncheckedItems.Select(x => x.Target.Path));
    }

    [Fact]
    public void WhatAClusterSharesRunsInEachEnvironmentOnIt()
    {
        var (old, cluster, ingress) = (Build("Cluster-1", "1.33") with { IsCluster = true }, Build("Cluster-1", "1.34") with { IsCluster = true, IsLatest = true }, Image(Ingress, "1"));
        var shared = Link(null, ItemKind.Cluster, "cluster-1", Container(Ingress, "1")).Place!;
        var environment = Link(null, Cluster("Cluster-1"), Container(Shop, "1")).Place!;

        var snapshot = Create(new InventoryAnswer([old, cluster, ingress], []), shared, environment);

        Assert.Empty(snapshot.GetEnvironments(old));
        Assert.Equal(["cluster-1", "test"], snapshot.GetEnvironments(cluster));
        Assert.Equal(["cluster-1", "test"], snapshot.GetEnvironments(ingress));
        Assert.Equal(("test", Shop), (Assert.Single(snapshot.UncheckedItems).Environment, snapshot.UncheckedItems[0].Target.Name));
    }

    [Fact]
    public void TheWorkerMakesActiveWhatIsNeededAndNothingInactive()
    {
        var suite = Build("suite", "2", isActive: false) with { IsBundle = true, IsLatest = true };
        var used = Image(Shop, "1", isActive: false);
        var inside = Build("cart", "1", isActive: false);
        var newest = Image(Ingress, "3", isActive: false) with { IsLatest = true };
        var closed = Image(Ingress, "2", isActive: false) with { Tags = ["prune", "line:2"] };
        var delivered = Image("registry.example.com/web/next", "1", isActive: false);
        var nextToo = Image("registry.example.com/web/next", "2", isActive: false) with { IsLatest = true };
        var unused = Image(Shop, "0");
        var last = Image(Shop, "5") with { IsLatest = true };
        var inventory = new InventoryAnswer([suite, used, inside, newest, closed, delivered, nextToo, unused, last], [CreateBundle(suite, ("registry.example.com/web/next", "1", []), (Shop, "1", [("cart", "1")]))]);

        var changes = ActivityPlanner.FindChanges(Create(inventory, Link(null, Container(Shop, "1")).Place!));

        Assert.Equal(new[] { suite, used, inside, newest, delivered, nextToo }.Select(x => x.ToString()).Order(StringComparer.Ordinal), changes.Select(x => x.Project.ToString()));
        Assert.All(changes, x => Assert.True(x.IsActive));
        Assert.Equal(["test"], changes.Single(x => x.Project == used).Tags);
        Assert.Equal(["test"], changes.Single(x => x.Project == inside).Tags);
    }

    /// <summary>Without the bundle, nobody would know what is inside of its containers. An unused cluster has no other version that is checked.</summary>
    [Fact]
    public void ABundleWithAContainerInUseAndTheLatestSbomOfAClusterBecomeActive()
    {
        var old = Build("suite", "7.0", isActive: false) with { IsBundle = true };
        var unused = Build("suite", "6.0", isActive: false) with { IsBundle = true };
        var shop = Image(Shop, "7");
        var cluster = Build("cluster-9", "1.34", isActive: false) with { IsCluster = true, IsLatest = true };
        var before = Build("cluster-9", "1.33", isActive: false) with { IsCluster = true };
        var inventory = new InventoryAnswer([old, unused, shop, cluster, before], [CreateBundle(old, (Shop, "7", []), (Ingress, "1", [])), CreateBundle(unused, (Shop, "6", []))]);

        var changes = ActivityPlanner.FindChanges(Create(inventory, Link(null, Container(Shop, "7")).Place!));

        Assert.Equal([cluster, old], changes.Where(x => x.IsActive && !x.Project.IsActive).Select(x => x.Project));
    }

    /// <summary>Whoever uploads the SBOM of a VM wants to have it checked, until its own time is over.</summary>
    [Fact]
    public void AnInactiveVmBecomesActiveWithAnUpload()
    {
        var vm = Build("web-01", "", isActive: false) with { IsVm = true, Version = null };
        var before = Build("WEB-01", "22.04", isActive: false) with { IsVm = true };
        var alone = Build("web-02", "22.04", isActive: false) with { IsVm = true };
        var retired = vm with { Uuid = Guid.NewGuid(), Name = "web-03", Tags = ["prune"] };
        var empty = vm with { Uuid = Guid.NewGuid(), Name = "web-04", LastImport = null };

        var over = vm with { Uuid = Guid.NewGuid(), Name = "web-05" };
        var snapshot = Create(new InventoryAnswer([vm, before, alone, retired, empty, over], []));
        BuildTime CreateTime(HubProject project, int days) => new(ExpiryRecord.CreateTarget(project), snapshot.ReadAt.AddDays(days), snapshot.ReadAt, "Key a", null);
        var times = new[] { CreateTime(vm, 20), CreateTime(retired, 20), CreateTime(over, -1) }.ToDictionary(x => x.Build.Key);

        var changes = ActivityPlanner.FindChanges(snapshot.AddExpiry(new ExpiryRecord { Builds = times }, snapshot.ReadAt));

        // Nobody uploads the old devices any more, so what somebody switched off stays off
        Assert.Equal([vm], changes.Where(x => x.IsActive).Select(x => x.Project));
    }

    [Fact]
    public void TheTagsFollowTheLinksAndOthersStay()
    {
        var (moved, right) = (Image(Shop, "1") with { Tags = ["env:old", "reviewed"] }, Image(Ingress, "1") with { Tags = ["ENV:Test"] });

        var change = Assert.Single(ActivityPlanner.FindChanges(Create(new InventoryAnswer([moved, right], []), Link(null, Container(Ingress, "1")).Place!)));

        Assert.Equal((moved, true, 0), (change.Project, change.IsActive, change.Tags.Count));
    }

    /// <summary>AC-020 of the specification: every build is in use where it was.</summary>
    [Fact]
    public void TheTagsBecomeLinksAndNothingChanges()
    {
        var cluster = Build("Cluster-1", "1.34") with { IsCluster = true, IsLatest = true, Tags = ["env:cluster-1", "env:contoso/test", "env:contoso/old"] };
        var ingress = Image(Ingress, "1") with { Tags = ["env:cluster-1", "env:contoso/test", "env:contoso/old"] };
        var shop = Image(Shop, "1") with { Tags = ["env:contoso/test", "env:alone"] };
        var cart = Build("cart", "1") with { Tags = ["env:contoso/test", "env:alone"] };
        var agent = Build("agent", "1") with { Tags = ["env:contoso/test"] };
        var unused = Image(Shop, "0") with { Tags = ["line:0"] };
        var suite = Build("suite", "1") with { IsBundle = true };
        List<HubProject> projects = [cluster, ingress, shop, cart, agent, unused, suite];
        List<Bundle> bundles = [CreateBundle(suite, (Shop, "1", [("cart", "1")]))];
        UncheckedContainer[] running = [new("contoso/old", new ContainerReference { Name = "registry.example.com/web/gone", Version = "1" })];

        var places = TagReader.Read(projects, new BundleLinks(projects, bundles, []), running, new Dictionary<string, FileAge> { ["contoso/test"] = new(_now, _now.AddDays(-1), _now) }, TimeSpan.FromDays(30), _now);

        Assert.Equal(["environments/alone", "clusters/cluster-1", "environments/contoso/old", "environments/contoso/test"], places.Select(x => x.Path));
        Assert.Equal([$"containers/{Ingress}/1"], GetPaths(places[1]));
        Assert.Equal(["clusters/Cluster-1", "containers/registry.example.com/web/gone/1"], GetPaths(places[2]));
        // The cluster and the container explain the rest
        Assert.Equal(["applications/agent/1", "clusters/Cluster-1", $"containers/{Shop}/1"], GetPaths(places[3]));
        Assert.All(places[3].Links, x => Assert.Equal((_now.AddDays(-1), _now.AddDays(30)), (x.DataFrom, x.EndsAt)));

        var snapshot = Create(new InventoryAnswer(projects, bundles), [.. places]);
        Assert.All(projects, x => Assert.Equal(EnvironmentTags.GetNames(x.Tags).Order(), snapshot.GetEnvironments(x).Order()));
        Assert.Empty(ActivityPlanner.FindChanges(snapshot));
    }

    [Theory]
    [InlineData(false, "cluster-1", null)]
    [InlineData(true, "test", null)]
    [InlineData(false, "other", "test")]
    [InlineData(false, "other", "other")]
    [InlineData(false, "shared", null)]
    public async Task NoNameIsAnEnvironmentAndACluster(bool isCluster, string name, string? cluster)
    {
        var kind = isCluster ? ItemKind.Cluster : ItemKind.Environment;
        var store = new MemoryPlaceStore();
        var token = TestContext.Current.CancellationToken;
        await store.TakeOverAsync([Link(null, Cluster("Cluster-1")).Place!, Link(null, ItemKind.Cluster, "shared", Container(Ingress, "1")).Place!], hasBuilds: true, token);

        await Assert.ThrowsAsync<CollectionException>(() => store.ChangeAsync(kind, name, cluster, x => Link(x, kind, name, Container(Shop, "1")), [], "Key a", token));

        Assert.Equal(["shared", "test"], (await store.GetAsync(token))!.Select(x => x.Name).Order());
    }

    private static PlaceChange Link(Place? old, params LinkTarget[] targets) => Link(old, ItemKind.Environment, "test", targets);

    private static PlaceChange Link(Place? old, ItemKind kind, string name, params LinkTarget[] targets) => PlaceEditor.Link(old, kind, name, targets, null, TimeSpan.FromDays(30), _now, "Key a");

    private static PlaceChange LinkFile(Place? old, DateTimeOffset time, bool isComplete, params (string Name, string Version)[] containers)
    {
        var file = new EnvironmentSbom { Name = "test", Timestamp = time, IsComplete = isComplete, Containers = containers.Select(x => new ContainerReference { Name = x.Name, Version = x.Version }).ToHashSet() };
        return PlaceEditor.Link(old, ItemKind.Environment, "test", [.. file.Containers.Select(LinkTarget.Create)], file, TimeSpan.FromDays(30), _now, "Key a");
    }

    private static IEnumerable<string> GetPaths(Place? place) => place!.Links.Select(x => x.Target.Path).Order(StringComparer.Ordinal);

    private static LinkTarget Bundle(string name, string version) => new(ItemKind.Bundle, name, version);

    private static LinkTarget Container(string name, string version) => new(ItemKind.Container, name, version);

    private static LinkTarget Application(string name, string version) => new(ItemKind.Application, name, version);

    private static LinkTarget Cluster(string name) => new(ItemKind.Cluster, name, null);

    private static Snapshot Create(InventoryAnswer inventory, params Place[] places) => new(_now, inventory, [], isComplete: false, [], places, []);

    private static HubProject Image(string name, string version, bool isActive = true) => Build(name, version, isActive) with { IsContainer = true };

    private static HubProject Build(string name, string version, bool isActive = true) =>
        new() { Uuid = Guid.NewGuid(), Name = name, Version = version, IsContainer = false, IsLatest = false, IsActive = isActive, Tags = [], LastImport = _now };

    private static Bundle CreateBundle(HubProject project, params (string Name, string Version, (string Name, string Version)[] Applications)[] containers) => new()
    {
        Project = project,
        Containers = containers.ToDictionary(x => new ContainerReference { Name = x.Name, Version = x.Version }, x => (IReadOnlySet<ApplicationReference>)x.Applications.Select(a => new ApplicationReference { Name = a.Name, Version = a.Version }).ToHashSet()),
    };
}
