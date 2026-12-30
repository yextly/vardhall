using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;

namespace Yextly.Vardhall.Collector.Tests;

/// <summary>What the bundles add to the plan: the applications inside the containers.</summary>
public sealed class UsagePlannerBundleTests
{
    private const string Test = "cluster-a/quillfern/test";
    private const string TestTag = $"env:{Test}";

    [Fact]
    public void AnApplicationSharedByTwoContainersIsInUseInTheEnvironmentsOfBoth()
    {
        var bundle = CreateBundle("7.0", (EnvironmentFile.Shop, "2.0", ["cart:1.0"]), (EnvironmentFile.Ingress, "3.0", ["cart:1.0"]));

        var plan = Plan([Application("cart", "1.0"), bundle.Project], [bundle], [Environment("a", (EnvironmentFile.Shop, "2.0")), Environment("b", (EnvironmentFile.Ingress, "3.0"))]);

        Assert.Equal(["env:a", "env:b"], Assert.Single(plan.Changes).Tags.Order());
    }

    [Fact]
    public void AnApplicationIsInUseEvenWhenItsContainerHasNoSbom()
    {
        var bundle = CreateBundle("7.0", (EnvironmentFile.Shop, "2.0", ["cart:1.0"]));

        var plan = Plan([Application("cart", "1.0", active: false), bundle.Project], [bundle], [Environment(Test, (EnvironmentFile.Shop, "2.0"))]);

        var change = Assert.Single(plan.Changes);
        Assert.True(change.IsActive);
        Assert.Equal([TestTag], change.Tags);
        Assert.Single(plan.Unknown);
    }

    [Fact]
    public void WhatAContainerSaysAboutItselfCountsBeforeItsBundle()
    {
        var bundle = CreateBundle("7.0", (EnvironmentFile.Shop, "2.0", ["cart:1.0"]));
        ContainerContent[] contents =
        [
            new(new ContainerReference { Name = EnvironmentFile.Shop, Version = "2.0" }, new HashSet<ApplicationReference> { new() { Name = "cart", Version = "2.0" } }),
            new(new ContainerReference { Name = EnvironmentFile.Ingress, Version = "3.0" }, new HashSet<ApplicationReference> { new() { Name = "proxy", Version = "1.0" } }),
        ];

        var plan = UsagePlanner.Create(
            [Application("cart", "1.0"), Application("cart", "2.0", active: false), Application("proxy", "1.0", active: false), Application("client", "1.0"), bundle.Project],
            [bundle],
            [Environment(Test, (EnvironmentFile.Shop, "2.0"), (EnvironmentFile.Ingress, "3.0"))],
            [],
            EnvironmentFile.Now,
            TimeSpan.FromDays(2),
            deactivateApplications: true,
            contents: contents);

        // The hub knows where the first one is not, and nothing about the client
        Assert.Equal(["cart:2.0", "proxy:1.0"], plan.Changes.Select(x => x.Project.ToString()));
        Assert.All(plan.Changes, x => Assert.True(x.IsActive && x.Tags.SetEquals([TestTag])));
    }

    [Fact]
    public void AnApplicationThatOnlyTheBundleStillNamesIsNotInUseAndStaysActive()
    {
        var bundle = CreateBundle("7.0", (EnvironmentFile.Shop, "2.0", ["cart:1.0"]));
        ContainerContent[] contents = [new(new ContainerReference { Name = EnvironmentFile.Shop, Version = "2.0" }, new HashSet<ApplicationReference> { new() { Name = "cart", Version = "2.0" } })];
        var old = Application("cart", "1.0") with { Tags = [TestTag, "env:other"] };
        UsagePlan Create(bool isComplete) => UsagePlanner.Create([old, Application("cart", "2.0") with { Tags = [TestTag] }, Application("chart", "1.0") with { Tags = [TestTag] }, bundle.Project], [bundle], [Environment(Test, (EnvironmentFile.Shop, "2.0")) with { IsComplete = isComplete }], ["other"], EnvironmentFile.Now, TimeSpan.FromDays(2), deactivateApplications: true, contents: contents);

        // A tag on something that is in no list was put there by a person
        var change = Assert.Single(Create(isComplete: true).Changes);
        Assert.Equal(("cart:1.0", true, 0), (change.Project.ToString(), change.IsActive, change.Tags.Count));
        Assert.Equal([TestTag], Assert.Single(Create(isComplete: false).Changes).Tags);
    }

    [Fact]
    public void WhatOnlyADeletedContainerListedStaysActive()
    {
        ContainerContent[] contents = [new(new ContainerReference { Name = EnvironmentFile.Shop, Version = "1.0" }, new HashSet<ApplicationReference> { new() { Name = "cart", Version = "1.0" } })];

        UsagePlan Create(string container) => UsagePlanner.Create([Application("cart", "1.0")], [], [Environment(Test, (container, "2.0"))], [], EnvironmentFile.Now, TimeSpan.FromDays(2), deactivateApplications: true, contents: contents);

        Assert.Empty(Create(EnvironmentFile.Ingress).Changes);
        // And another version of the container is not blamed for the missing list
        Assert.Empty(Create(EnvironmentFile.Shop).Unlinked);
    }

    [Fact]
    public void WhatAClusterSharesGivesItsApplicationsToEachEnvironment()
    {
        var bundle = CreateBundle("7.0", (EnvironmentFile.Ingress, "3.0", ["proxy:1.0"]));
        var cluster = Environment("cluster-a", (EnvironmentFile.Ingress, "3.0"));

        var plan = Plan([Application("proxy", "1.0"), bundle.Project], [bundle], [cluster, Environment(Test, (EnvironmentFile.Shop, "2.0")) with { Cluster = "cluster-a" }]);

        Assert.Equal(["env:cluster-a", TestTag], Assert.Single(plan.Changes).Tags.Order());
    }

    [Fact]
    public void AnApplicationThatNoBundleListsIsNeverTouched()
    {
        var bundle = CreateBundle("7.0", (EnvironmentFile.Shop, "2.0", ["cart:2.0"]));

        Assert.Empty(Plan([Application("cart", "1.0"), Application("client", "1.0", active: false), bundle.Project], [bundle], [Environment(Test, (EnvironmentFile.Shop, "2.0"))]).Changes);
    }

    [Fact]
    public void AnApplicationWithoutAnSbomIsReportedAndMarkedOnceItArrives()
    {
        var bundle = CreateBundle("7.0", (EnvironmentFile.Shop, "2.0", ["cart:1.0"]));
        var empty = Application("cart", "1.0") with { LastImport = null };
        var environments = new[] { Environment(Test, (EnvironmentFile.Shop, "2.0")) };

        foreach (var projects in new HubProject[][] { [bundle.Project], [bundle.Project, empty] })
        {
            var plan = Plan(projects, [bundle], environments);
            Assert.Empty(plan.Changes);
            Assert.Empty(plan.Problems);
            Assert.Equal($"cart:1.0 in {EnvironmentFile.Shop}:2.0", string.Join(", ", plan.UnknownApplications.Select(x => $"{x.Application} in {x.Container}")));
        }

        var later = Plan([bundle.Project, Application("cart", "1.0")], [bundle], environments);
        Assert.Empty(later.UnknownApplications);
        Assert.Equal([TestTag], Assert.Single(later.Changes).Tags);
    }

    [Fact]
    public void AnUnusedBundleBecomesInactiveWithItsApplicationsAndContainers()
    {
        var old = CreateBundle("7.0", (EnvironmentFile.Shop, "1.0", ["cart:1.0", "shared:1.0"]));
        var current = CreateBundle("7.1", (EnvironmentFile.Shop, "2.0", ["cart:2.0", "shared:1.0"]));

        var plan = Plan(
            [Container("1.0"), Container("2.0"), Application("cart", "1.0"), Application("cart", "2.0"), Application("shared", "1.0"), old.Project, current.Project],
            [old, current],
            [Environment(Test, (EnvironmentFile.Shop, "2.0"))]);

        Assert.Equal(["cart:1.0", $"{EnvironmentFile.Shop}:1.0", "suite:7.0"], Inactive(plan));
    }

    [Fact]
    public void UnusedApplicationsAndBundlesStayActiveUnlessAsked()
    {
        var old = CreateBundle("7.0", (EnvironmentFile.Shop, "1.0", ["cart:1.0"]));
        var current = CreateBundle("7.1", (EnvironmentFile.Shop, "2.0", ["cart:2.0"]));

        var plan = Plan(
            [Container("1.0"), Container("2.0"), Application("cart", "1.0") with { Tags = [TestTag] }, Application("cart", "2.0"), old.Project, current.Project],
            [old, current],
            [Environment(Test, (EnvironmentFile.Shop, "2.0"))],
            deactivateApplications: false);

        // The tags are right in both cases, and containers do not depend on the option
        Assert.Equal([$"{EnvironmentFile.Shop}:1.0"], Inactive(plan));
        Assert.Empty(plan.Changes.Single(x => x.Project.ToString() == "cart:1.0").Tags);
        Assert.Equal([TestTag], plan.Changes.Single(x => x.Project.ToString() == "cart:2.0").Tags);
    }

    [Fact]
    public void WhatTheNewestBundleDeliversStaysActive()
    {
        var newest = CreateBundle("8.0", (EnvironmentFile.Shop, "3.0", ["cart:3.0"]));
        newest = newest with { Project = newest.Project with { IsLatest = true } };
        var line = CreateBundle("7.9", (EnvironmentFile.Shop, "2.9", ["cart:2.9"]));
        line = line with { Project = line.Project with { Tags = ["line:7"] } };

        var projects = new[] { Container("3.0"), Container("2.9"), Application("cart", "3.0"), Application("cart", "2.9"), newest.Project, line.Project };

        Assert.Empty(Plan(projects, [newest, line], [Environment(Test, (EnvironmentFile.Ingress, "1.0"))]).Changes);
    }

    [Fact]
    public void ThePruneMarkCountsAlsoForWhatTheNewestBundleDelivers()
    {
        var newest = CreateBundle("8.0", (EnvironmentFile.Shop, "3.0", ["cart:3.0"]));
        newest = newest with { Project = newest.Project with { IsLatest = true } };
        var pruned = new[] { Container("3.0") with { Tags = ["prune"] }, Application("cart", "3.0") with { Tags = ["prune"] }, newest.Project };

        Assert.Equal(["cart:3.0", $"{EnvironmentFile.Shop}:3.0"], Inactive(Plan(pruned, [newest], [Environment(Test, (EnvironmentFile.Ingress, "1.0"))])));
    }

    [Fact]
    public void TheApplicationsOfTheLatestContainerStayActive()
    {
        var bundle = CreateBundle("7.0", (EnvironmentFile.Shop, "3.0", ["cart:3.0"]));

        Assert.Empty(Plan([Container("3.0") with { IsLatest = true }, Application("cart", "3.0"), bundle.Project], [bundle], [Environment(Test, (EnvironmentFile.Ingress, "1.0"))]).Changes);
    }

    [Theory]
    [InlineData(EnvironmentFile.Shop, "2.0")]
    [InlineData("mirror.example.com/web/shop", "1.0")]
    public void AContainerThatNoBundleListsKeepsApplicationsAndTheirEnvironments(string name, string version)
    {
        var bundle = CreateBundle("7.0", (EnvironmentFile.Shop, "1.0", ["cart:1.0"]));
        var known = Project(EnvironmentFile.Ingress, "3.0") with { IsContainer = true, Tags = [TestTag] };
        var projects = new[] { known, Container("0.9"), Application("cart", "1.0") with { Tags = [TestTag] }, bundle.Project };

        var plan = Plan(projects, [bundle], [Environment(Test, (name, version), (EnvironmentFile.Ingress, "3.0"))]);

        // Containers do not depend on the bundles, so an unused one still becomes inactive
        Assert.Equal([$"{EnvironmentFile.Shop}:0.9"], Inactive(plan));
        Assert.Single(plan.Changes);
        Assert.Equal([$"{name}:{version}"], plan.Unlinked.Select(x => x.ToString()));
        Assert.Empty(plan.Problems);
    }

    [Fact]
    public void AContainerOfOthersIsNotExpectedInABundle()
    {
        var bundle = CreateBundle("7.0", (EnvironmentFile.Shop, "1.0", ["cart:1.0"]), (EnvironmentFile.Ingress, "2.0", []));

        var plan = Plan([Application("cart", "1.0"), bundle.Project], [bundle], [Environment(Test, (EnvironmentFile.Ingress, "3.0"), ("registry.example.com/base/cache", "1.0"))]);

        Assert.Empty(plan.Unlinked);
        Assert.Equal(["cart:1.0", "suite:7.0"], Inactive(plan));
    }

    [Fact]
    public void AProblemKeepsApplicationsAndBundlesActive()
    {
        var bundle = CreateBundle("7.0", (EnvironmentFile.Shop, "1.0", ["cart:1.0"]));
        var projects = new[] { Application("cart", "1.0") with { Tags = [TestTag] }, bundle.Project };

        Assert.Empty(Plan(projects, [bundle], [Environment("other", (EnvironmentFile.Ingress, "3.0"))]).Changes);
        Assert.Empty(Plan(projects, [bundle], [Environment(Test, (EnvironmentFile.Ingress, "3.0")) with { IsComplete = false }]).Changes);
    }

    [Theory]
    [InlineData("cart")]
    [InlineData("suite")]
    public void AFailedUploadOfALatestApplicationOrBundleMakesNothingInactive(string name)
    {
        var bundle = CreateBundle("7.0", (EnvironmentFile.Shop, "1.0", ["cart:1.0"]));
        var empty = Application(name, "9.0") with { IsLatest = true, LastImport = null };

        var plan = Plan([Application("cart", "1.0"), bundle.Project, empty], [bundle], [Environment(Test, (EnvironmentFile.Ingress, "3.0"))]);

        Assert.Empty(plan.Changes);
        Assert.Contains("has no SBOM", Assert.Single(plan.Problems), StringComparison.Ordinal);
    }

    [Fact]
    public void ABundleInUseStaysActiveEvenWhenMarkedForPruning()
    {
        var bundle = CreateBundle("7.0", (EnvironmentFile.Shop, "1.0", ["cart:1.0"]));
        bundle = bundle with { Project = bundle.Project with { Tags = ["line:7", "prune"] } };

        Assert.Empty(Inactive(Plan([Application("cart", "1.0"), bundle.Project], [bundle], [Environment(Test, (EnvironmentFile.Shop, "1.0"))])));
        Assert.Equal(["cart:1.0", "suite:7.0"], Inactive(Plan([Application("cart", "1.0"), bundle.Project], [bundle], [Environment(Test, (EnvironmentFile.Ingress, "1.0"))])));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AContainerListedWithoutApplicationsIsAMissingLink(bool deactivateApplications)
    {
        var old = CreateBundle("7.0", (EnvironmentFile.Shop, "1.0", ["cart:1.0"]));
        var forgotten = CreateBundle("7.1", (EnvironmentFile.Shop, "2.0", []));
        var projects = new[] { Application("cart", "1.0") with { Tags = [TestTag] }, old.Project, forgotten.Project };

        var plan = Plan(projects, [old, forgotten], [Environment(Test, (EnvironmentFile.Shop, "2.0"))], deactivateApplications);

        Assert.Empty(plan.Changes);
        Assert.Equal([$"{EnvironmentFile.Shop}:2.0"], plan.Unlinked.Select(x => x.ToString()));
    }

    [Fact]
    public void AnApplicationWhoseVersionDiffersOnlyInCaseMakesNothingInactive()
    {
        var unused = CreateBundle("7.0", (EnvironmentFile.Shop, "1.0", ["cart:1.0-RC1"]));
        var used = CreateBundle("7.1", (EnvironmentFile.Shop, "2.0", ["cart:1.0-rc1"]));

        var plan = Plan([Application("cart", "1.0-RC1"), unused.Project, used.Project], [unused, used], [Environment(Test, (EnvironmentFile.Shop, "2.0"))]);

        Assert.Empty(plan.Changes);
        Assert.Contains("cart:1.0-RC1", Assert.Single(plan.Problems), StringComparison.Ordinal);
    }

    [Fact]
    public void AnEntryWithoutAnSbomCanBeAMissingBundle()
    {
        var unused = CreateBundle("7.0", (EnvironmentFile.Shop, "1.0", ["cart:1.0"]));
        var failed = Project("portal-suite", "1.0") with { IsEmpty = true, LastImport = null };
        HubProject[] projects = [Container("1.0"), Application("cart", "1.0"), unused.Project];
        var environments = new[] { Environment(Test, ("registry.example.com/web/portal", "1.0")) };

        var plan = Plan([.. projects, failed], [unused], environments);

        // The containers do not depend on the bundles
        Assert.Equal([$"{EnvironmentFile.Shop}:1.0"], Inactive(plan));
        Assert.Equal([failed], plan.Empty);
        Assert.Equal(3, Inactive(Plan([.. projects, failed with { IsActive = false }], [unused], environments)).Count());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ApplicationsKeepTheirTagWhenAnEnvironmentSuddenlyListsOnlyUnknownContainers(bool deactivateApplications)
    {
        var bundle = CreateBundle("7.0", (EnvironmentFile.Shop, "1.0", ["cart:1.0"]));

        var plan = Plan([Application("cart", "1.0") with { Tags = [TestTag] }, bundle.Project], [bundle], [Environment(Test, ("registry.example.com/base/cache", "1.0"))], deactivateApplications);

        Assert.Empty(plan.Changes);
        Assert.Contains(Test, Assert.Single(plan.Problems), StringComparison.Ordinal);
    }

    [Fact]
    public void AMissingLinkInTheFileOfTheClusterKeepsTheTagsOfItsEnvironments()
    {
        var bundle = CreateBundle("7.0", (EnvironmentFile.Shop, "1.0", ["cart:1.0"]), (EnvironmentFile.Ingress, "1.0", ["proxy:1.0"]));

        var plan = Plan(
            [Application("cart", "1.0") with { Tags = [TestTag] }, Application("proxy", "1.0") with { Tags = [TestTag] }, bundle.Project],
            [bundle],
            [Environment("cluster-a", (EnvironmentFile.Shop, "2.0")), Environment(Test, (EnvironmentFile.Ingress, "1.0")) with { Cluster = "cluster-a" }]);

        Assert.Empty(plan.Changes);
    }

    [Fact]
    public void TheNewestContainerWithoutABundleHoldsTheApplicationsBack()
    {
        var old = CreateBundle("7.0", (EnvironmentFile.Shop, "1.0", ["shared:1.0"]));

        var plan = Plan([Container("2.0") with { IsLatest = true }, Application("shared", "1.0"), old.Project], [old], [Environment(Test, (EnvironmentFile.Ingress, "1.0"))]);

        Assert.Empty(plan.Changes);
        Assert.Equal([$"{EnvironmentFile.Shop}:2.0"], plan.Unlinked.Select(x => x.ToString()));
    }

    [Fact]
    public void AnEmptyBundleThatCountsAsTheLatestIsAProblem()
    {
        var bundle = CreateBundle("7.0", (EnvironmentFile.Shop, "1.0", ["cart:1.0"]));
        var empty = CreateBundle("8.0");
        empty = empty with { Project = empty.Project with { IsLatest = true, LastImport = null } };

        var plan = Plan([Container("1.0"), Application("cart", "1.0"), bundle.Project, empty.Project], [bundle, empty], [Environment(Test, (EnvironmentFile.Ingress, "1.0"))]);

        Assert.Empty(plan.Changes);
        Assert.Single(plan.Problems);
    }

    [Fact]
    public void ATagIsAddedBeforeAnotherIsTakenAway()
    {
        var old = CreateBundle("7.0", (EnvironmentFile.Shop, "1.0", ["cart:1.0"]));
        var current = CreateBundle("7.1", (EnvironmentFile.Shop, "2.0", ["cart:2.0"]));

        var plan = Plan([Application("cart", "1.0") with { Tags = [TestTag] }, Application("cart", "2.0"), old.Project, current.Project], [old, current], [Environment(Test, (EnvironmentFile.Shop, "2.0"))], deactivateApplications: false);

        Assert.Equal(["cart:2.0", "cart:1.0"], plan.Changes.Select(x => x.Project.ToString()));
    }

    [Fact]
    public void ASecondRunChangesNothing()
    {
        var old = CreateBundle("7.0", (EnvironmentFile.Shop, "1.0", ["cart:1.0"]));
        var current = CreateBundle("7.1", (EnvironmentFile.Shop, "2.0", ["cart:2.0"]));
        var environments = new[] { Environment(Test, (EnvironmentFile.Shop, "2.0")) };
        var projects = new[] { Container("1.0"), Container("2.0"), Application("cart", "1.0"), Application("cart", "2.0"), old.Project, current.Project };

        var changes = Plan(projects, [old, current], environments).Changes.ToDictionary(x => x.Project.Uuid);
        HubProject Apply(HubProject x) => changes.TryGetValue(x.Uuid, out var c) ? x with { IsActive = c.IsActive, Tags = [.. c.Tags] } : x;

        Assert.Equal(5, changes.Count);
        Assert.Empty(Plan([.. projects.Select(Apply)], [old with { Project = Apply(old.Project) }, current with { Project = Apply(current.Project) }], environments).Changes);
    }

    private static IEnumerable<string> Inactive(UsagePlan plan) => plan.Changes.Where(x => !x.IsActive).Select(x => x.Project.ToString()).Order(StringComparer.Ordinal);

    private static Bundle CreateBundle(string version, params (string Name, string Version, string[] Applications)[] containers) => new()
    {
        Project = Project("suite", version) with { IsBundle = true },
        Containers = containers.ToDictionary(
            x => new ContainerReference { Name = x.Name, Version = x.Version },
            x => (IReadOnlySet<ApplicationReference>)x.Applications.Select(a => new ApplicationReference { Name = a.Split(':')[0], Version = a.Split(':')[1] }).ToHashSet()),
    };

    private static HubProject Container(string version) => Project(EnvironmentFile.Shop, version) with { IsContainer = true };

    private static HubProject Application(string name, string version, bool active = true) => Project(name, version) with { IsActive = active };

    private static HubProject Project(string name, string version) => new()
    {
        Uuid = Guid.NewGuid(),
        Name = name,
        Version = version,
        IsContainer = false,
        IsLatest = false,
        IsActive = true,
        LastImport = EnvironmentFile.Now,
        Tags = [],
    };

    private static EnvironmentSbom Environment(string name, params (string Name, string Version)[] containers) => new()
    {
        Name = name,
        Timestamp = EnvironmentFile.Now,
        IsComplete = true,
        Containers = containers.Select(x => new ContainerReference { Name = x.Name, Version = x.Version }).ToHashSet(),
    };

    private static UsagePlan Plan(IReadOnlyList<HubProject> projects, IReadOnlyList<Bundle> bundles, IReadOnlyList<EnvironmentSbom> environments, bool deactivateApplications = true) =>
        UsagePlanner.Create(projects, bundles, environments, [], EnvironmentFile.Now, TimeSpan.FromDays(2), deactivateApplications);
}
