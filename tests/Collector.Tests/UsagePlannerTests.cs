using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Hub;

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
        UsagePlanner.Create(projects, environments, removed ?? [], EnvironmentFile.Now, MaximumAge);
}
