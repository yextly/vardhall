using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;

namespace Yextly.Vardhall.Collector.Tests;

public sealed class UsagePlannerTests
{
    private const string Test = "cluster-a/quillfern/test";
    private const string Production = "cluster-a/quillfern/prod";

    private static readonly TimeSpan MaximumAge = TimeSpan.FromDays(2);

    [Fact]
    public void ABuildInUseIsTaggedAndMadeActive()
    {
        var plan = Plan([Build("1.0", active: false)], [Environment(Test, "1.0"), Environment(Production, "1.0")]);

        var change = Assert.Single(plan.Changes);
        Assert.True(change.IsActive);
        Assert.Equal([$"env:{Production}", $"env:{Test}"], change.Tags.Order());
        Assert.Empty(plan.Problems);
    }

    [Fact]
    public void ABuildNobodyUsesBecomesInactive()
    {
        var plan = Plan([Build("1.0"), Build("2.0", tags: Tag(Test))], [Environment(Test, "2.0")]);

        var change = Assert.Single(plan.Changes);
        Assert.Equal("1.0", change.Project.Version);
        Assert.False(change.IsActive);
    }

    [Fact]
    public void TheNewestBuildStaysActiveEvenWhenNobodyUsesIt()
    {
        Assert.Empty(Plan([Build("1.0", tags: Tag(Test)), Build("2.0", latest: true)], [Environment(Test, "1.0")]).Changes);
    }

    [Fact]
    public void AnUpdatedEnvironmentMovesItsTag()
    {
        var plan = Plan([Build("1.0", tags: Tag(Test)), Build("2.0")], [Environment(Test, "2.0")]);

        Assert.Equal(["2.0", "1.0"], plan.Changes.Select(x => x.Project.Version));
        Assert.Equal([Tag(Test)], plan.Changes[0].Tags);
        Assert.Empty(plan.Changes[1].Tags);
        Assert.False(plan.Changes[1].IsActive);
    }

    [Fact]
    public void ASecondRunChangesNothing()
    {
        var projects = new[] { Build("1.0"), Build("2.0", active: false), Build("3.0", latest: true) };
        var environments = new[] { Environment(Test, "2.0"), Environment(Production, "1.0") };

        var plan = Plan(projects, environments);

        Assert.NotEmpty(plan.Changes);
        Assert.Empty(Plan(Apply(projects, plan), environments).Changes);
    }

    [Fact]
    public void AnEnvironmentWithoutAFileKeepsItsBuilds()
    {
        var plan = Plan([Build("1.0", tags: Tag(Production)), Build("2.0", tags: Tag(Test))], [Environment(Test, "2.0")]);

        Assert.Empty(plan.Changes);
        Assert.Contains(Production, Assert.Single(plan.Problems), StringComparison.Ordinal);
    }

    [Fact]
    public void AnEnvironmentRemovedOnPurposeLosesItsBuilds()
    {
        var plan = Plan([Build("1.0", tags: Tag(Production)), Build("2.0", tags: Tag(Test))], [Environment(Test, "2.0")], removed: [Production]);

        var change = Assert.Single(plan.Changes);
        Assert.False(change.IsActive);
        Assert.Empty(change.Tags);
        Assert.Empty(plan.Problems);
    }

    [Fact]
    public void AnEnvironmentWithAFileCannotBeRemoved()
    {
        Assert.Throws<CollectionException>(() => Plan([Build("1.0", tags: Tag(Test))], [Environment(Test, "1.0")], removed: [Test]));
    }

    [Fact]
    public void RemovingAnUnknownEnvironmentIsReportedAndDoesNotStopTheRun()
    {
        var plan = Plan([Build("1.0")], [Environment(Test, "1.0")], removed: [Production]);

        Assert.Equal([Production], plan.AlreadyRemoved);
        Assert.Single(plan.Changes);
        Assert.Empty(plan.Problems);
    }

    [Theory]
    [InlineData(-49)]
    [InlineData(2)]
    public void AFileWithAnImplausibleDateAddsBuildsButTakesNoneAway(int hours)
    {
        var file = Environment(Test, "2.0") with { Timestamp = EnvironmentFile.Now.AddHours(hours) };

        var plan = Plan([Build("1.0", tags: Tag(Test)), Build("2.0", active: false), Build("3.0")], [file]);

        var change = Assert.Single(plan.Changes);
        Assert.Equal("2.0", change.Project.Version);
        Assert.True(change.IsActive);
        Assert.Single(plan.Problems);
    }

    [Theory]
    [InlineData("mirror.example.com/web/shop")]
    [InlineData("web/shop")]
    [InlineData("SHOP")]
    public void AContainerUnderAnotherNameMakesNoBuildInactive(string name)
    {
        var environment = Environment(Production, "2.0") with { Containers = new HashSet<ContainerReference> { new() { Name = name, Version = "1.0" }, new() { Name = EnvironmentFile.Shop, Version = "2.0" } } };

        var plan = Plan([Build("1.0"), Build("2.0", tags: Tag(Production))], [environment]);

        Assert.Empty(plan.Changes);
        Assert.Contains($"{EnvironmentFile.Shop}:1.0", Assert.Single(plan.Problems), StringComparison.Ordinal);
    }

    [Fact]
    public void TheCaseOfARepositoryDoesNotMatterButThatOfATagDoes()
    {
        var upper = new ContainerReference { Name = EnvironmentFile.Shop.ToUpperInvariant(), Version = "1.0-rc" };
        var environment = Environment(Test) with { Containers = new HashSet<ContainerReference> { upper } };

        Assert.Empty(Plan([Build("1.0-rc", tags: Tag(Test))], [environment]).Changes);
        Assert.Single(Plan([Build("1.0-RC", tags: Tag(Test))], [environment]).Unknown);
    }

    [Fact]
    public void AnEnvironmentWhoseContainersAllLeftTheHubKeepsItsBuilds()
    {
        var plan = Plan([Build("1.0", tags: Tag(Test))], [Environment(Test, "2.0")]);

        Assert.Empty(plan.Changes);
        Assert.Contains(Test, Assert.Single(plan.Problems), StringComparison.Ordinal);
    }

    [Fact]
    public void AnEnvironmentThatOnlyRunsContainersOfOthersIsNoProblem()
    {
        var plan = Plan([Build("1.0", latest: true)], [Environment(Test, "9.9")]);

        Assert.Empty(plan.Problems);
        Assert.Single(plan.Unknown);
    }

    [Fact]
    public void AnEmptyFileChangesNothing()
    {
        var plan = Plan([Build("1.0", tags: Tag(Test))], [Environment(Test)]);

        Assert.Empty(plan.Changes);
        Assert.Single(plan.Problems);
    }

    [Fact]
    public void AnIncompleteFileAddsBuildsButTakesNoneAway()
    {
        var plan = Plan([Build("1.0", tags: Tag(Test)), Build("2.0", active: false)], [Environment(Test, "2.0") with { IsComplete = false }]);

        var change = Assert.Single(plan.Changes);
        Assert.Equal("2.0", change.Project.Version);
        Assert.True(change.IsActive);
        Assert.Single(plan.Problems);
    }

    [Fact]
    public void AProblemWithOneEnvironmentKeepsTheUnusedBuildsOfAllActive()
    {
        // The environment with the problem may be the one that uses build 1.0
        var plan = Plan([Build("1.0"), Build("2.0", tags: Tag(Test))], [Environment(Test, "2.0"), Environment(Production) with { IsComplete = false }]);

        Assert.Empty(plan.Changes);
    }

    [Fact]
    public void WhatAClusterSharesIsInUseInEachOfItsEnvironments()
    {
        var plan = Plan(
            [Build("1.0"), Build("3.0", name: EnvironmentFile.Ingress)],
            [EnvironmentOnly(Test, "1.0"), Cluster("cluster-a", "3.0"), Cluster("cluster-b", "3.0")]);

        Assert.Equal(["env:cluster-a", $"env:{Test}", "env:cluster-b"], plan.Changes.Single(x => x.Project.Name == EnvironmentFile.Ingress).Tags.Order());
        Assert.Equal([$"env:{Test}"], plan.Changes.Single(x => x.Project.Name == EnvironmentFile.Shop).Tags);
        Assert.Empty(plan.Problems);
    }

    [Fact]
    public void AnEnvironmentWithoutTheFileOfItsClusterIsAProblem()
    {
        var plan = Plan([Build("1.0"), Build("2.0")], [EnvironmentOnly(Test, "1.0")]);

        Assert.Contains("cluster-a", Assert.Single(plan.Problems), StringComparison.Ordinal);
        Assert.Equal(["1.0"], plan.Changes.Select(x => x.Project.Version));
    }

    [Fact]
    public void AContainerWithoutAnSbomIsReported()
    {
        var plan = Plan([Build("1.0")], [Environment(Test, "1.0", "9.9"), Environment(Production, "9.9")]);

        Assert.Equal([$"{EnvironmentFile.Shop}:9.9"], plan.Unknown.Select(x => x.ToString()));
        Assert.Empty(plan.Problems);
    }

    [Fact]
    public void AProjectThatIsNotAContainerIsNeverTouched()
    {
        var application = Build("1.0", tags: Tag(Production)) with { IsContainer = false };

        var plan = Plan([application], [Environment(Test, "1.0")]);

        Assert.Empty(plan.Changes);
        Assert.Empty(plan.Problems);
        Assert.Single(plan.Unknown);
    }

    [Fact]
    public void TheCaseOfATagDoesNotMatter()
    {
        Assert.Empty(Plan([Build("1.0", tags: "ENV:Cluster-A/Quillfern/Test")], [Environment("cluster-a/quillfern/TEST", "1.0")]).Changes);
    }

    [Fact]
    public void OtherTagsAreNotEnvironments()
    {
        Assert.Empty(Plan([Build("1.0", tags: ["bundle:7", Tag(Test)])], [Environment(Test, "1.0")]).Changes);
    }

    [Fact]
    public void ContainersOfOthersOnASharedClusterAreNoProblemInALaterRunEither()
    {
        var projects = new[] { Build("3.0", name: EnvironmentFile.Ingress), Build("4.0", name: EnvironmentFile.Ingress) };

        var after = Apply(projects, Plan(projects, [EnvironmentOnly(Test, "9.9"), Cluster("cluster-a", "3.0")]));
        var plan = Plan(after, [EnvironmentOnly(Test, "9.9"), Cluster("cluster-a", "4.0")]);

        Assert.Empty(plan.Problems);
        Assert.Equal(["env:cluster-a", $"env:{Test}"], plan.Changes.Single(x => x.Project.Version == "4.0").Tags.Order());
        Assert.False(plan.Changes.Single(x => x.Project.Version == "3.0").IsActive);
    }

    [Fact]
    public void TheNewestBuildOfEachLineStaysActiveEvenWhenNobodyUsesIt()
    {
        var plan = Plan([Build("1.4.9", tags: "line:1.4"), Build("1.4.10", tags: "line:1.4"), Build("1.5.2", tags: "LINE:1.5"), Build("2.0", latest: true)], [Environment(Test, "2.0")]);

        Assert.Equal(["1.4.9"], Inactive(plan));
    }

    [Theory]
    [InlineData("1.4.9", "1.4.10")]
    [InlineData("1.4.0-rc.2", "1.4.0")]
    [InlineData("1.4.0-rc.9", "1.4.0-rc.10")]
    [InlineData("1.4", "1.4.1")]
    [InlineData("1.4.08", "1.4.9")]
    [InlineData("1.4.20260131220000123456789", "1.4.20260131220000123456790")]
    public void TheHighestVersionIsTheNewest(string older, string newer)
    {
        Assert.Equal([older], Inactive(Plan([Build(newer, tags: "line:1.4"), Build(older, tags: "line:1.4"), Build("2.0")], [Environment(Test, "2.0")])));
    }

    [Fact]
    public void TheLastUploadStaysActiveTooBecauseAVersionMayBeNoNumber()
    {
        var first = Build("f3a1", tags: "line:1.4") with { LastImport = EnvironmentFile.Now.AddDays(-3) };
        var second = Build("c7d2", tags: "line:1.4") with { LastImport = EnvironmentFile.Now.AddDays(-2) };
        var last = Build("a9e4", tags: "line:1.4") with { LastImport = EnvironmentFile.Now.AddDays(-1) };

        Assert.Equal(["c7d2"], Inactive(Plan([last, first, second, Build("2.0")], [Environment(Test, "2.0")])));
    }

    [Fact]
    public void TheSameLineOfAnotherContainerIsAnotherLine()
    {
        Assert.Empty(Inactive(Plan([Build("1.4.1", tags: "line:1.4"), Build("1.4.2", name: EnvironmentFile.Ingress, tags: "line:1.4"), Build("2.0")], [Environment(Test, "2.0")])));
    }

    [Fact]
    public void ALineMarkedForPruningIsClosedUntilItsNextBuild()
    {
        var closed = new[] { Build("1.4.1", active: false, tags: "line:1.4"), Build("1.4.2", tags: ["line:1.4", "Prune"]), Build("2.0", tags: Tag(Test)) };

        // The build before does not come back in its place
        var change = Assert.Single(Plan(closed, [Environment(Test, "2.0")]).Changes);
        Assert.Equal(("1.4.2", false), (change.Project.Version, change.IsActive));

        Assert.Equal(["1.4.2"], Inactive(Plan([.. closed, Build("1.4.3", tags: "line:1.4")], [Environment(Test, "2.0")])));
    }

    [Fact]
    public void TheLatestBuildCanBeMarkedForPruningToo()
    {
        Assert.Equal(["1.0"], Inactive(Plan([Build("1.0", latest: true, tags: "prune"), Build("3.0", name: EnvironmentFile.Ingress)], [Environment(Test) with { Containers = new HashSet<ContainerReference> { new() { Name = EnvironmentFile.Ingress, Version = "3.0" } } }])));
    }

    [Fact]
    public void ABuildInUseStaysActiveEvenWhenMarkedForPruning()
    {
        Assert.Empty(Plan([Build("1.0", tags: ["line:1", "prune", Tag(Test)])], [Environment(Test, "1.0")]).Changes);
    }

    [Fact]
    public void TakingThePruneMarkAwayTurnsTheChecksOnAgain()
    {
        var change = Assert.Single(Plan([Build("1.4.2", active: false, tags: "line:1.4"), Build("2.0", tags: Tag(Test))], [Environment(Test, "2.0")]).Changes);

        Assert.True(change.IsActive);
        Assert.Empty(change.Tags);
    }

    [Fact]
    public void AFailedUploadOfTheLatestBuildMakesNoOtherBuildInactive()
    {
        var empty = Build("3.0", latest: true) with { IsContainer = false };

        var plan = Plan([Build("1.0"), Build("2.0", tags: Tag(Test)), empty], [Environment(Test, "2.0")]);

        Assert.Empty(plan.Changes);
        Assert.Contains("has no SBOM", Assert.Single(plan.Problems), StringComparison.Ordinal);
        Assert.Equal(["1.0"], Inactive(Plan([Build("1.0"), Build("2.0", tags: Tag(Test)), empty with { LastImport = EnvironmentFile.Now }], [Environment(Test, "2.0")])));
    }

    [Fact]
    public void TheLatestSbomOfAClusterIsInUseInItsEnvironments()
    {
        var old = CreateCluster("1.32.0", latest: false, tags: Tag(Test));
        var current = CreateCluster("1.33.4", latest: true);
        var shared = Cluster("cluster-a", "3.0");
        var other = CreateCluster("1.31.0", latest: true) with { Name = "cluster-b" };
        HubProject[] projects = [old, current, other, Build("1.0"), Build("3.0", name: EnvironmentFile.Ingress)];
        EnvironmentSbom[] environments = [shared, EnvironmentOnly(Test, "1.0"), Environment(Production, "1.0")];

        var plan = Plan(projects, environments);

        Assert.Empty(plan.Problems);
        var changes = plan.Changes.Where(x => x.Project.IsCluster).ToList();
        Assert.Equal([current.Uuid, old.Uuid], changes.Select(x => x.Project.Uuid));
        Assert.Equal([Tag("cluster-a"), Tag(Test)], changes[0].Tags.Order());
        Assert.Empty(changes[1].Tags);
        Assert.False(changes[1].IsActive);
        Assert.Empty(Plan(Apply(projects, plan), environments).Changes);
    }

    [Fact]
    public void AClusterStaysInUseWhereAnEnvironmentSentNoFile()
    {
        var cluster = CreateCluster("1.33.4", latest: true, tags: Tag(Production));

        Assert.Empty(Plan([cluster, Build("1.0", tags: Tag(Production))], []).Changes);
        Assert.Empty(Assert.Single(Plan([cluster], [], removed: [Production]).Changes).Tags);
    }

    [Fact]
    public void AClusterStaysInUseWhereTheFileIsIncomplete()
    {
        var cluster = CreateCluster("1.33.4", latest: true, tags: Tag(Test));
        var file = Environment(Test, "1.0") with { IsComplete = false };

        Assert.DoesNotContain(Plan([cluster, Build("1.0", tags: Tag(Test))], [file]).Changes, x => x.Project.IsCluster);
        Assert.Empty(Assert.Single(Plan([cluster, Build("1.0", tags: Tag(Test))], [file with { IsComplete = true }]).Changes, x => x.Project.IsCluster).Tags);
    }

    [Fact]
    public void AnEnvironmentThatOnlyAClusterHasIsKnownWhenItIsRemoved()
    {
        Assert.Equal(["other"], Plan([CreateCluster("1.33.4", latest: true, tags: Tag(Test))], [], removed: [Test, "other"]).AlreadyRemoved);
    }

    [Fact]
    public void ABuildWhoseSbomCameLaterIsInUseWhereAnEarlierRunFoundIt()
    {
        var build = Build("1.0");
        UncheckedContainer[] remembered = [new(Test, new ContainerReference { Name = EnvironmentFile.Shop, Version = "1.0" })];
        UsagePlan PlanWith(params EnvironmentSbom[] environments) => UsagePlanner.Create([build, Build("2.0", tags: Tag(Test))], [], environments, [], EnvironmentFile.Now, MaximumAge, deactivateApplications: false, remembered);
        ProjectChange? FindChange(UsagePlan plan) => plan.Changes.SingleOrDefault(x => x.Project.Uuid == build.Uuid);

        foreach (var plan in new[] { PlanWith(), PlanWith(Environment(Test, "2.0") with { IsComplete = false }) })
        {
            Assert.Equal((true, Tag(Test)), (FindChange(plan)!.IsActive, Assert.Single(FindChange(plan)!.Tags)));
        }

        // A complete file says that it is gone
        Assert.False(FindChange(PlanWith(Environment(Test, "2.0")))!.IsActive);
    }

    [Fact]
    public void AnEnvironmentWithoutAFileIsAProblemAlsoWhenNoBuildHasItsTag()
    {
        var plan = UsagePlanner.Create([Build("1.0")], [], [], [], EnvironmentFile.Now, MaximumAge, deactivateApplications: false, [new(Test, new ContainerReference { Name = EnvironmentFile.Shop, Version = "9.9" })]);

        Assert.Contains("no file", Assert.Single(plan.Problems), StringComparison.Ordinal);
        Assert.Empty(plan.Changes);
    }

    [Theory]
    [InlineData("alone", 0)]
    [InlineData("with cluster", 0)]
    [InlineData("older cluster", 5)]
    [InlineData("no cluster file", null)]
    [InlineData("incomplete cluster", null)]
    [InlineData("nothing known", null)]
    public void TheDataAreFromTheOlderFileOfAnEnvironmentAndItsCluster(string state, int? hours)
    {
        var cluster = Cluster("cluster-a", "3.0");
        EnvironmentSbom[] files = state switch
        {
            "alone" => [Environment(Test, "1.0")],
            "with cluster" => [EnvironmentOnly(Test, "1.0"), cluster],
            "older cluster" => [EnvironmentOnly(Test, "1.0"), cluster with { Timestamp = EnvironmentFile.Now.AddHours(-5) }],
            "incomplete cluster" => [EnvironmentOnly(Test, "1.0"), cluster with { IsComplete = false }],
            "nothing known" => [Environment(Test, "9.9")],
            _ => [EnvironmentOnly(Test, "1.0")],
        };

        var file = Plan([Build("1.0", tags: Tag(Test)), Build("3.0", name: EnvironmentFile.Ingress)], files).Files[Test];

        Assert.Equal(new TrustedFile(EnvironmentFile.Now, hours is { } x ? EnvironmentFile.Now.AddHours(-x) : null), file);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public void AFileOlderThanTheLastOneTakesNothingAway(int hours, bool isOlder)
    {
        var plan = UsagePlanner.Create([Build("1.0"), Build("2.0", tags: Tag(Test))], [], [Environment(Test, "1.0")], [], EnvironmentFile.Now, MaximumAge, deactivateApplications: false, findLastFile: x => x == Test ? EnvironmentFile.Now.AddHours(hours) : null);

        Assert.Equal((isOlder, !isOlder, isOlder ? 1 : 0), (plan.Files.Count == 0, plan.Changes.Any(x => x.Project.Version == "2.0"), plan.Problems.Count));
        Assert.Contains(plan.Changes, x => x.Project.Version == "1.0" && x.Tags.Contains(Tag(Test)));
    }

    private static HubProject CreateCluster(string version, bool latest, params string[] tags) =>
        Build(version, latest: latest, name: "cluster-a", tags: tags) with { IsContainer = false, IsCluster = true, LastImport = EnvironmentFile.Now };

    private static IEnumerable<string?> Inactive(UsagePlan plan) => plan.Changes.Where(x => !x.IsActive).Select(x => x.Project.Version);

    // Without a cluster file every environment would have a problem, so most tests use one without a cluster
    private static EnvironmentSbom Environment(string name, params string[] versions) => EnvironmentOnly(name, versions) with { Cluster = null };

    private static EnvironmentSbom EnvironmentOnly(string name, params string[] versions) => new()
    {
        Name = name,
        Cluster = "cluster-a",
        Timestamp = EnvironmentFile.Now,
        IsComplete = true,
        Containers = versions.Select(x => new ContainerReference { Name = EnvironmentFile.Shop, Version = x }).ToHashSet(),
    };

    private static List<HubProject> Apply(IReadOnlyList<HubProject> projects, UsagePlan plan)
    {
        var changes = plan.Changes.ToDictionary(x => x.Project.Uuid);
        return [.. projects.Select(x => changes.TryGetValue(x.Uuid, out var c) ? x with { IsActive = c.IsActive, Tags = [.. c.Tags] } : x)];
    }

    private static EnvironmentSbom Cluster(string name, string version) => EnvironmentOnly(name) with
    {
        Cluster = null,
        Containers = new HashSet<ContainerReference> { new() { Name = EnvironmentFile.Ingress, Version = version } },
    };

    private static HubProject Build(string version, bool active = true, bool latest = false, string name = EnvironmentFile.Shop, params string[] tags) => new()
    {
        Uuid = Guid.NewGuid(),
        Name = name,
        Version = version,
        IsContainer = true,
        IsLatest = latest,
        IsActive = active,
        Tags = tags,
    };

    private static string Tag(string environment) => $"env:{environment}";

    private static UsagePlan Plan(IReadOnlyList<HubProject> projects, IReadOnlyList<EnvironmentSbom> environments, IReadOnlyList<string>? removed = null) =>
        UsagePlanner.Create(projects, [], environments, removed ?? [], EnvironmentFile.Now, MaximumAge, deactivateApplications: false);
}
