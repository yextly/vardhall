using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Expiry;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Views;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>When each build and each link ends, without a host.</summary>
public sealed class ExpiryPlanTests
{
    private const string Shop = "registry.example.com/web/shop";
    private const string Ingress = "registry.example.com/base/ingress";

    private static readonly DateTimeOffset _now = new(2026, 1, 31, 22, 0, 0, TimeSpan.Zero);

    /// <summary>AC-013 of the specification.</summary>
    [Theory]
    [InlineData(8 * 24, EndState.Live)]
    [InlineData((7 * 24) + 1, EndState.Live)]
    [InlineData(7 * 24, EndState.Soon)]
    [InlineData(1, EndState.Soon)]
    public void ALinkEndsSoonInTheLastSevenDays(int hours, EndState expected)
    {
        var end = Assert.Single(Plan([], [CreatePlace("test", (Container(Shop, "1"), hours / 24.0, hours == 1 ? -7 : 0))]).Links);

        Assert.Equal((expected, _now.AddHours(hours)), (end.State, end.EndsAt));
    }

    /// <summary>AC-012: whatever the reason for the delay was, the pages say it for the whole time first.</summary>
    [Theory]
    [InlineData(-40, null, EndState.Soon, 7.0)]
    [InlineData(-40, 0.0, EndState.Soon, 7.0)]
    [InlineData(-1, -6.9, EndState.Soon, 0.1)]
    [InlineData(-1, -7.0, EndState.Over, 0.0)]
    [InlineData(3, -4.0, EndState.Soon, 3.0)]
    [InlineData(0, -7.0, EndState.Over, 0.0)]
    public void NothingIsOverBeforeItWasAnnounced(double left, double? announced, EndState expected, double until)
    {
        var old = Build("cart", "1");
        var plan = Plan([old, Build("cart", "2") with { IsLatest = true }], [CreatePlace("test", (Container(Shop, "1"), left, announced))], (old, left, announced));

        Assert.Equal((expected, _now.AddDays(until)), (Assert.Single(plan.Links).State, plan.Links.Single().EndsAt));
        Assert.Equal((expected, (DateTimeOffset?)_now.AddDays(until)), (plan.Find(old)!.State, plan.Find(old)!.EndsAt));
    }

    /// <summary>AC-008: nothing is copied to the content.</summary>
    [Fact]
    public void WhatIsInsideCountsAsLongAsWhatHoldsIt()
    {
        var (suite, shop, cart) = (Build("suite", "1") with { IsBundle = true }, Image(Shop, "1"), Build("cart", "1"));
        List<HubProject> projects = [suite, shop, cart, .. Newest(suite, shop, cart)];
        // It is known what is inside of the newest one too, so there is no doubt
        List<Bundle> bundles = [CreateBundle(suite, (Shop, "1", [("cart", "1")])), CreateBundle(projects[3], (Shop, "99", [("cart", "99")]))];
        (HubProject, double, double?)[] times = [(suite, -1, -9), (shop, -1, -9), (cart, -1, -9)];

        Assert.All(new[] { suite, shop, cart }, x => Assert.Equal(EndState.Over, Plan(projects, [], bundles, times).Find(x)!.State));
        // Through an environment, or by its own time
        Assert.All(new[] { suite, shop, cart }, x => Assert.Equal(_now.AddDays(20), Plan(projects, [CreatePlace("test", (new(ItemKind.Bundle, "SUITE", "1"), 20, null))], bundles, times).Find(x)!.EndsAt));
        Assert.All(new[] { suite, shop, cart }, x => Assert.Equal(_now.AddDays(90), Plan(projects, [], bundles, [(suite, 90, null), .. times[1..]]).Find(x)!.EndsAt));
        // A container holds its applications. The bundle is the only one that says which
        var plan = Plan(projects, [], bundles, [times[0], (shop, 90, null), times[2]]);
        Assert.All(new[] { suite, shop, cart }, x => Assert.Equal(EndState.Live, plan.Find(x)!.State));
        plan = Plan(projects, [], [.. bundles, CreateBundle(projects[3], (Shop, "1", [("cart", "1")]))], [times[0], (shop, 90, null), times[2]]);
        Assert.Equal(EndState.Over, plan.Find(suite)!.State);
    }

    /// <summary>AC-011, before anything can be retired.</summary>
    [Fact]
    public void SharedContentStaysWithTheLastOneThatHoldsIt()
    {
        var (one, two, shop) = (Build("suite", "1") with { IsBundle = true }, Build("suite", "2") with { IsBundle = true }, Image(Shop, "1"));
        List<HubProject> projects = [one, two, shop, .. Newest(one, shop)];

        var plan = Plan(projects, [], [CreateBundle(one, (Shop, "1", [])), CreateBundle(two, (Shop, "1", []))], (one, -1, -9), (two, 3, -4), (shop, -1, -9));

        Assert.Equal((EndState.Over, EndState.Soon, EndState.Soon), (plan.Find(one)!.State, plan.Find(two)!.State, plan.Find(shop)!.State));
        Assert.Equal(_now.AddDays(3), plan.Find(shop)!.EndsAt);
    }

    /// <summary>Without the bundle, nobody would know what is inside of the container that runs.</summary>
    [Fact]
    public void ABundleStaysForAContainerThatRunsAndDoesNotHoldTheRest()
    {
        var (suite, shop, ingress) = (Build("suite", "1") with { IsBundle = true }, Image(Shop, "1"), Image(Ingress, "1"));
        List<HubProject> projects = [suite, shop, ingress, .. Newest(suite, shop, ingress)];

        var plan = Plan(projects, [CreatePlace("test", (Container(Shop, "1"), 20, null))], [CreateBundle(suite, (Shop, "1", []), (Ingress, "1", []))], (suite, -1, -9), (shop, -1, -9), (ingress, -1, -9));

        Assert.Equal([_now.AddDays(20), _now.AddDays(20)], new[] { suite, shop }.Select(x => plan.Find(x)!.EndsAt!.Value));
        Assert.Equal(EndState.Over, plan.Find(ingress)!.State);
    }

    [Fact]
    public void TheNewestBuildsAndTheirContentStay()
    {
        var (suite, shop, cart) = (Build("suite", "2") with { IsBundle = true, IsLatest = true }, Image(Shop, "1"), Build("cart", "1"));
        var closed = Image(Ingress, "1") with { IsLatest = true, Tags = ["prune"] };
        List<HubProject> projects = [suite, shop, cart, closed, .. Newest(shop, cart)];

        var plan = Plan(projects, [], [CreateBundle(suite, (Shop, "1", [("cart", "1")]))], [.. projects.Select(x => (x, -1.0, (double?)-9))]);

        Assert.All(projects.Except([closed]), x => Assert.Equal((null, EndState.Live, null), (plan.Find(x)!.EndsAt, plan.Find(x)!.State, plan.Find(x)!.Doubt)));
        // The time of a retired one is over, and nothing says anything about it any more
        Assert.Null(plan.Find(closed));
    }

    /// <summary>It stays active while a bundle that is over is still active, so the page has to show it like the bundle.</summary>
    [Theory]
    [InlineData(-3.0, EndState.Soon)]
    [InlineData(-9.0, EndState.Over)]
    public void WhatATagRetiredIsShownUntilItIsInactive(double announced, EndState expected)
    {
        var cart = Build("cart", "1") with { Tags = ["prune"] };
        var target = ExpiryRecord.CreateTarget(cart);
        var time = new BuildTime(target, _now.AddDays(-2), _now.AddDays(-40), "Vardhall", _now.AddDays(announced)) { RetiredAt = _now.AddDays(-40), RetiredBy = "Vardhall" };
        var record = CreateRecord((cart, -2, announced));
        record = record with { HasRetirements = true, Builds = new Dictionary<(ItemKind, (string, string?)), BuildTime>(record.Builds) { [target.Key] = time } };

        var plan = Create([cart], [], []).AddExpiry(record, _now).Expiry!;

        Assert.Equal((expected, _now.AddDays(announced + 7)), (plan.Find(cart)!.State, plan.Find(cart)!.EndsAt));
        Assert.Equal(expected == EndState.Soon, plan.IsWaitingToEnd(cart));
    }

    [Theory]
    [InlineData(20, new string[0])]
    [InlineData(-9, new[] { "web-01" })]
    public void AnEnvironmentSaysWhichOfItsVmsAreOld(double left, string[] expected)
    {
        var places = new[]
        {
            CreatePlace("test", (new(ItemKind.Cluster, "cluster-1", null), 20, null)),
            CreatePlace("cluster-1", (new(ItemKind.Vm, "Web-01", null), 20, null)) with { Kind = ItemKind.Cluster },
            CreatePlace("web-01", (Container(Shop, "1"), left, -9)) with { Kind = ItemKind.Vm },
            CreatePlace("db-01", (Container(Shop, "1"), left, -9)) with { Kind = ItemKind.Vm },
        };
        var snapshot = Create([], [], places).AddExpiry(CreateRecord(), _now);

        Assert.Equal(expected, EnvironmentView.GetDetail(snapshot, "test")!.VmsWithOldReports);
        Assert.Empty(EnvironmentView.GetDetail(snapshot, "test")!.OldClusters);
        var overview = OverviewView.Create(snapshot);
        Assert.Equal((0, left < 0 ? 2 : 0), (overview.OverEnvironments.Count, overview.OverVms.Count));
    }

    [Fact]
    public void AnEnvironmentSaysWhenItsClusterIsOld()
    {
        var place = CreatePlace("test", (new(ItemKind.Cluster, "Cluster-1", null), 20, null));
        IReadOnlyList<string> Find(double left)
        {
            var snapshot = Create([], [], [place, CreatePlace("cluster-1", (Container(Shop, "1"), left, -9), (Container(Ingress, "1"), 20, null)) with { Kind = ItemKind.Cluster }]).AddExpiry(CreateRecord(), _now);
            return EnvironmentView.GetDetail(snapshot, "test")!.OldClusters;
        }

        Assert.Empty(Find(20));
        Assert.Equal(["cluster-1"], Find(-1));
    }

    /// <summary>One that is over stays until somebody takes it away, and must not hide the others.</summary>
    [Fact]
    public void AnEnvironmentCanHaveBothOnTheOverview()
    {
        var snapshot = Create([], [], [CreatePlace("test", (Container(Shop, "1"), -1, -9), (Container(Shop, "2"), 5, -2))]).AddExpiry(CreateRecord(), _now);

        var overview = OverviewView.Create(snapshot);

        Assert.Equal(["test"], overview.EndingEnvironments);
        Assert.Equal(["test"], overview.OverEnvironments);
    }

    /// <summary>AC-014.</summary>
    [Fact]
    public void ADoubtKeepsWhatItIsAbout()
    {
        var (cart, shop) = (Build("cart", "1"), Image(Ingress, "1"));
        List<HubProject> projects = [cart, shop, .. Newest(cart, shop)];
        (HubProject, double, double?)[] times = [(cart, -1, -9), (shop, -1, -9)];
        List<Bundle> bundles = [CreateBundle(Build("suite", "1") with { IsBundle = true }, (Shop, "6", [("cart", "0")]))];

        // Nobody knows what is inside of the container that runs
        var plan = Plan(projects, [CreatePlace("test", (Container(Shop, "7"), 20, null))], bundles, times);
        Assert.Contains($"containers/{Shop}/7", plan.Find(cart)!.Doubt, StringComparison.Ordinal);
        Assert.Equal((null, EndState.Live, EndState.Over), (plan.Find(cart)!.EndsAt, plan.Find(cart)!.State, plan.Find(shop)!.State));
        // One that does not run any more says nothing
        Assert.Equal(EndState.Over, Plan(projects, [CreatePlace("test", (Container(Shop, "7"), -1, -9))], bundles, times).Find(cart)!.State);

        // The same for one that nobody reported, while it counts by itself
        var alone = Image(Shop, "7");
        Assert.NotNull(Plan([.. projects, alone, .. Newest(alone)], [], [.. bundles, CreateBundle(Build("suite", "2") with { IsBundle = true }, (Shop, "99", [("cart", "0")]))], [.. times, (alone, 20, null)]).Find(cart)!.Doubt);

        // An upload of the latest one failed
        plan = Plan([cart, shop, Build("CART", "2") with { IsLatest = true, LastImport = null, IsEmpty = true }], [], [], times);
        Assert.Contains("has no SBOM", plan.Find(cart)!.Doubt, StringComparison.Ordinal);
        Assert.Null(plan.Find(cart)!.EndsAt);
    }

    /// <summary>What runs may only add to what stays.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADoubtAlsoKeepsTheOtherContainersOfABundle(bool isRunning)
    {
        var (suite, shop, ingress) = (Build("suite", "1") with { IsBundle = true }, Image(Shop, "1"), Image(Ingress, "1"));
        var failed = Build("suite", "2") with { IsBundle = true, IsLatest = true, LastImport = null, IsEmpty = true };
        List<HubProject> projects = [suite, shop, ingress, failed, .. Newest(shop, ingress)];
        List<Place> places = isRunning ? [CreatePlace("test", (Container(Shop, "1"), 20, null))] : [];

        var plan = Plan(projects, places, [CreateBundle(suite, (Shop, "1", []), (Ingress, "1", []))], [(suite, -1, -9), (shop, -1, -9), (ingress, -1, -9)]);

        Assert.All(new[] { suite, shop, ingress }, x => Assert.Equal(EndState.Live, plan.Find(x)!.State));
    }

    [Theory]
    [InlineData(CheckMode.Off, true)]
    [InlineData(CheckMode.Count, false)]
    public void WithoutCountingNothingEnds(CheckMode mode, bool hasStarted)
    {
        var old = Build("cart", "1");
        List<HubProject> projects = [old, .. Newest(old)];
        var record = CreateRecord((old, -9, -9)) with { Mode = mode, StartedAt = hasStarted ? _now.AddDays(-50) : null };

        var plan = ExpiryPlan.Create(Create(projects, [], [CreatePlace("test", (Container(Shop, "1"), -9, -9))]), record, InstanceLimits.Default, _now);

        Assert.All(plan.Builds, x => Assert.Equal(EndState.Live, x.State));
        Assert.All(plan.Links, x => Assert.Equal(EndState.Live, x.State));
    }

    [Fact]
    public void AClusterAndAnEntryWithoutAnSbomHaveNoTime()
    {
        var (cluster, empty, old) = (Build("cluster-1", "1.33") with { IsCluster = true }, Build("cart", "1") with { LastImport = null }, Build("agent", "0", isActive: false));

        var plan = Plan([cluster, empty, old], []);

        Assert.All(new[] { cluster, empty, old }, x => Assert.Null(plan.Find(x)));
    }

    /// <summary>Whoever uploads or renews an inactive build wants to have it checked, and what is inside too.</summary>
    [Fact]
    public void WhatSomebodyRenewedBecomesActiveWithItsContent()
    {
        var (suite, shop, cart) = (Build("suite", "1", isActive: false) with { IsBundle = true }, Image(Shop, "1", isActive: false), Build("cart", "1", isActive: false));
        var (over, given, closed) = (Build("agent", "1", isActive: false), Build("agent", "2", isActive: false), Build("agent", "3", isActive: false) with { Tags = ["prune"] });
        List<HubProject> projects = [suite, shop, cart, over, given, closed, .. Newest(suite, shop, cart, over)];
        var snapshot = Create(projects, [CreateBundle(suite, (Shop, "1", [("cart", "1")]))], []);
        var record = CreateRecord((suite, 20, null), (over, -1, null), (given, 20, null), (closed, 20, null));
        record = record with { Builds = record.Builds.ToDictionary(x => x.Key, x => x.Key == ExpiryRecord.CreateTarget(given).Key ? x.Value with { RenewedBy = "Vardhall" } : x.Value) };

        var changes = ActivityPlanner.FindChanges(snapshot.AddExpiry(record, _now));

        Assert.Equal(new[] { cart, shop, suite }.Select(x => x.Uuid).Order(), changes.Select(x => x.Project.Uuid).Order());
        Assert.All(changes, x => Assert.True(x.IsActive));
    }

    /// <summary>Its age decides whether a VM without an environment is in use, and not the other way round. A retired one is announced before the end.</summary>
    [Theory]
    [InlineData(20, null, false, true, true)]
    [InlineData(3, -4.0, false, true, true)]
    [InlineData(-9, -9.0, false, false, false)]
    [InlineData(20, null, true, false, true)]
    public void AVmWithoutAnEnvironmentIsInUseUntilItIsOver(double left, double? announced, bool isRetired, bool isInUse, bool staysActive)
    {
        var vm = Build("web-01", "x") with { Version = null, IsVm = true };
        var record = CreateRecord((vm, left, announced)) with { Mode = CheckMode.On, HasRetirements = true };
        if (isRetired)
        {
            record = record with { Builds = record.Builds.ToDictionary(x => x.Key, x => x.Value with { RetiredAt = _now }) };
        }

        var snapshot = Create([vm], [], []).AddExpiry(record, _now);

        Assert.Equal((isInUse, false), (snapshot.IsInUse(vm), snapshot.IsLinked(vm)));
        Assert.Equal(staysActive, !ActivityPlanner.FindChanges(snapshot).Any(x => !x.IsActive));
        // An environment that has it holds it
        var linked = Create([vm], [], [CreatePlace("test", (new(ItemKind.Vm, "web-01", null), 20, null))]).AddExpiry(record, _now);
        Assert.Equal((true, true), (linked.IsInUse(vm), linked.IsLinked(vm)));
    }

    private static ExpiryPlan Plan(IReadOnlyList<HubProject> projects, IReadOnlyList<Place> places, params (HubProject Project, double Left, double? Announced)[] times) => Plan(projects, places, [], times);

    private static ExpiryPlan Plan(IReadOnlyList<HubProject> projects, IReadOnlyList<Place> places, IReadOnlyList<Bundle> bundles, params (HubProject Project, double Left, double? Announced)[] times) =>
        ExpiryPlan.Create(Create(projects, bundles, places), CreateRecord(times), InstanceLimits.Default, _now);

    private static ExpiryRecord CreateRecord(params (HubProject Project, double Left, double? Announced)[] times) => new()
    {
        StartedAt = _now.AddDays(-50),
        Builds = times.Select(x => new BuildTime(ExpiryRecord.CreateTarget(x.Project), _now.AddDays(x.Left), _now.AddDays(-30), "Key a", x.Announced is { } at ? _now.AddDays(at) : null)).ToDictionary(x => x.Build.Key),
    };

    private static Place CreatePlace(string name, params (LinkTarget Target, double Left, double? Announced)[] links) => new()
    {
        Kind = ItemKind.Environment,
        Name = name,
        IsKindKnown = true,
        Links = [.. links.Select(x => new PlaceLink { Target = x.Target, DataFrom = _now, RenewedAt = _now, RenewedBy = "Key a", EndsAt = _now.AddDays(x.Left), AnnouncedAt = x.Announced is { } at ? _now.AddDays(at) : null })],
    };

    // A newer one of each, so the others can end
    private static IEnumerable<HubProject> Newest(params HubProject[] projects) => projects.Select(x => x with { Uuid = Guid.NewGuid(), Version = "99", IsLatest = true, IsActive = true, Tags = [] });

    private static Snapshot Create(IReadOnlyList<HubProject> projects, IReadOnlyList<Bundle> bundles, IReadOnlyList<Place> places) => new(_now, new InventoryAnswer(projects, bundles), [], isComplete: false, [], places, []);

    private static LinkTarget Container(string name, string version) => new(ItemKind.Container, name, version);

    private static HubProject Image(string name, string version, bool isActive = true) => Build(name, version, isActive) with { IsContainer = true };

    private static HubProject Build(string name, string version, bool isActive = true) =>
        new() { Uuid = Guid.NewGuid(), Name = name, Version = version, IsContainer = false, IsLatest = false, IsActive = isActive, Tags = [], LastImport = _now };

    private static Bundle CreateBundle(HubProject project, params (string Name, string Version, (string Name, string Version)[] Applications)[] containers) => new()
    {
        Project = project,
        Containers = containers.ToDictionary(x => new ContainerReference { Name = x.Name, Version = x.Version }, x => (IReadOnlySet<ApplicationReference>)x.Applications.Select(a => new ApplicationReference { Name = a.Name, Version = a.Version }).ToHashSet()),
    };
}
