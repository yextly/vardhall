using Grpc.Core;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Plugins.Tests;

/// <summary>What Vardhall relies on, whatever the plugin is. Each plugin has a class that starts it with some data and inherits these tests.</summary>
public abstract class PluginContractTests
{
    private protected abstract Task<TestedPlugin> StartAsync();

    [Fact]
    public async Task ItDescribesItself()
    {
        await using var plugin = await StartAsync();

        var plugins = await DescribeAsync(plugin);

        Assert.NotEmpty(plugins);
        Assert.Equal(plugins.Count, plugins.Select(x => x.Id).Distinct().Count());
        Assert.All(plugins, x =>
        {
            Assert.Matches("^[a-z0-9]+(-[a-z0-9]+)*$", x.Id);
            Assert.NotEmpty(x.Name);
            Assert.Equal(1, x.ContractVersion);
            Assert.NotEmpty(x.Kinds);
            Assert.DoesNotContain(PluginKind.Unspecified, x.Kinds);
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("wrong")]
    [InlineData(TestedPlugin.Key + "x")]
    public async Task WithoutItsKeyItSaysNothing(string? key)
    {
        await using var plugin = await StartAsync();
        var headers = key == null ? [] : TestedPlugin.Headers(key);

        await AssertFailsAsync(plugin, StatusCode.Unauthenticated, async () => await plugin.Host.DescribeAsync(new DescribeRequest(), headers));

        // Unimplemented is the answer of a service that is not in this container
        var kinds = (await DescribeAsync(plugin)).SelectMany(x => x.Kinds).ToHashSet();
        var inventory = kinds.Contains(PluginKind.Inventory) ? StatusCode.Unauthenticated : StatusCode.Unimplemented;
        var findings = kinds.Contains(PluginKind.CveFindings) ? StatusCode.Unauthenticated : StatusCode.Unimplemented;
        await AssertFailsAsync(plugin, inventory, () => TestedPlugin.ReadAsync(plugin.Inventory.GetBuilds(new BuildsRequest(), headers)));
        await AssertFailsAsync(plugin, inventory, () => TestedPlugin.ReadAsync(plugin.Inventory.GetComponents(new ComponentsRequest(), headers)));
        await AssertFailsAsync(plugin, findings, () => TestedPlugin.ReadAsync(plugin.Findings.GetFindings(new FindingsRequest(), headers)));
    }

    [Fact]
    public async Task AnUnknownPluginIsAnError()
    {
        await using var plugin = await StartAsync();

        foreach (var call in await GetCallsAsync(plugin, "another"))
        {
            await AssertFailsAsync(plugin, StatusCode.NotFound, () => call(null));
        }
    }

    [Fact]
    public async Task AFailureOfTheSourceIsNeverAnEmptyAnswer()
    {
        await using var plugin = await StartAsync();
        var calls = await GetCallsAsync(plugin);
        plugin.Fail();

        foreach (var call in calls)
        {
            var failure = await AssertFailsAsync(plugin, null, () => call(null));
            Assert.Contains(failure.StatusCode, new[] { StatusCode.Unavailable, StatusCode.FailedPrecondition });
            Assert.NotEmpty(failure.Status.Detail);
        }
    }

    [Fact]
    public async Task ASlowSourceIsGivenUpInTime()
    {
        await using var plugin = await StartAsync();

        foreach (var call in await GetCallsAsync(plugin))
        {
            var isGivenUp = plugin.Block();
            await AssertFailsAsync(plugin, StatusCode.DeadlineExceeded, () => call(DateTime.UtcNow.AddMilliseconds(500)));
            // Otherwise the requests of a slow day would add up
            await isGivenUp.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task EveryFindingNamesWhatCameBeforeIt()
    {
        await using var plugin = await StartAsync();

        foreach (var description in (await DescribeAsync(plugin)).Where(x => x.Kinds.Contains(PluginKind.CveFindings)))
        {
            var parts = await TestedPlugin.ReadAsync(plugin.Findings.GetFindings(new FindingsRequest { PluginId = description.Id }, TestedPlugin.Headers()));
            var builds = new Dictionary<string, BuildResult>();
            var vulnerabilities = new HashSet<string>();

            Assert.Contains(parts, x => x.PartCase == FindingsPart.PartOneofCase.Finding);
            foreach (var part in parts)
            {
                switch (part.PartCase)
                {
                    case FindingsPart.PartOneofCase.Build:
                        Assert.True(builds.TryAdd(part.Build.BuildId, part.Build));
                        Assert.NotEqual(Outcome.Unspecified, part.Build.Outcome);
                        Assert.Equal(part.Build.Outcome == Outcome.NotChecked, part.Build.Reason.Length > 0);
                        break;
                    case FindingsPart.PartOneofCase.Vulnerability:
                        Assert.True(vulnerabilities.Add(part.Vulnerability.Id));
                        Assert.Contains(part.Vulnerability.Number, part.Vulnerability.Numbers);
                        Assert.NotEmpty(part.Vulnerability.Source);
                        break;
                    case FindingsPart.PartOneofCase.Finding:
                        Assert.Contains(part.Finding.VulnerabilityId, vulnerabilities);
                        Assert.Contains(part.Finding.BuildId, builds.Keys);
                        Assert.NotEmpty(part.Finding.Component.Name);
                        break;
                    case FindingsPart.PartOneofCase.Unchecked:
                        Assert.True(builds[part.Unchecked.BuildId].KnowsUnchecked);
                        break;
                    case FindingsPart.PartOneofCase.Problem:
                        Assert.NotEmpty(part.Problem);
                        break;
                    default:
                        Assert.Fail("A part is empty.");
                        break;
                }
            }
        }
    }

    [Fact]
    public async Task EveryBuildIsThereOnceAndHasItsComponents()
    {
        await using var plugin = await StartAsync();

        foreach (var description in (await DescribeAsync(plugin)).Where(x => x.Kinds.Contains(PluginKind.Inventory)))
        {
            var builds = await TestedPlugin.ReadAsync(plugin.Inventory.GetBuilds(new BuildsRequest { PluginId = description.Id }, TestedPlugin.Headers()));

            Assert.NotEmpty(builds);
            Assert.Equal(builds.Count, builds.Select(x => x.Id).Distinct().Count());
            Assert.All(builds, x =>
            {
                Assert.NotEmpty(x.Name);
                Assert.NotEqual(BuildKind.Unspecified, x.Kind);
                Assert.True((x.Kind == BuildKind.Bundle) || (x.Containers.Count == 0));
            });
            foreach (var build in builds.Where(x => x.SbomImportedAt != null))
            {
                await TestedPlugin.ReadAsync(plugin.Inventory.GetComponents(new ComponentsRequest { PluginId = description.Id, BuildId = build.Id }, TestedPlugin.Headers()));
            }

            foreach (var id in new[] { "", "../project", Guid.Empty.ToString() })
            {
                await AssertFailsAsync(plugin, StatusCode.NotFound, () => TestedPlugin.ReadAsync(plugin.Inventory.GetComponents(new ComponentsRequest { PluginId = description.Id, BuildId = id }, TestedPlugin.Headers())));
            }
        }
    }

    private static async Task<IReadOnlyList<PluginDescription>> DescribeAsync(TestedPlugin plugin) =>
        (await plugin.Host.DescribeAsync(new DescribeRequest(), TestedPlugin.Headers(), cancellationToken: TestContext.Current.CancellationToken)).Plugins;

    /// <summary>Every call that reads the source, for the kinds that the plugins in this container have.</summary>
    private static async Task<IReadOnlyList<Func<DateTime?, Task>>> GetCallsAsync(TestedPlugin plugin, string? otherId = null)
    {
        var result = new List<Func<DateTime?, Task>>();
        foreach (var description in await DescribeAsync(plugin))
        {
            var id = otherId ?? description.Id;
            if (description.Kinds.Contains(PluginKind.Inventory))
            {
                var build = (await TestedPlugin.ReadAsync(plugin.Inventory.GetBuilds(new BuildsRequest { PluginId = description.Id }, TestedPlugin.Headers()))).First(x => x.SbomImportedAt != null).Id;
                result.Add(x => TestedPlugin.ReadAsync(plugin.Inventory.GetBuilds(new BuildsRequest { PluginId = id }, TestedPlugin.Headers(), x)));
                result.Add(x => TestedPlugin.ReadAsync(plugin.Inventory.GetComponents(new ComponentsRequest { PluginId = id, BuildId = build }, TestedPlugin.Headers(), x)));
            }

            if (description.Kinds.Contains(PluginKind.CveFindings))
            {
                result.Add(x => TestedPlugin.ReadAsync(plugin.Findings.GetFindings(new FindingsRequest { PluginId = id }, TestedPlugin.Headers(), x)));
            }
        }

        return result;
    }

    private static async Task<RpcException> AssertFailsAsync(TestedPlugin plugin, StatusCode? code, Func<Task> call)
    {
        var failure = await Assert.ThrowsAsync<RpcException>(call);
        Assert.Equal(code ?? failure.StatusCode, failure.StatusCode);
        Assert.All(plugin.Secrets, x => Assert.DoesNotContain(x, failure.Status.Detail, StringComparison.OrdinalIgnoreCase));
        return failure;
    }
}
