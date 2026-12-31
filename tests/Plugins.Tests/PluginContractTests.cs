using System.Globalization;
using System.Text;
using Grpc.Core;
using Yextly.Vardhall.Collector.Tests;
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
        var lifecycle = kinds.Contains(PluginKind.Lifecycle) ? StatusCode.Unauthenticated : StatusCode.Unimplemented;
        var fixes = kinds.Contains(PluginKind.Fixes) ? StatusCode.Unauthenticated : StatusCode.Unimplemented;
        await AssertFailsAsync(plugin, fixes, () => TestedPlugin.ReadAsync(plugin.Fixes.GetFixes(new FixesRequest(), headers)));
        var platform = kinds.Contains(PluginKind.Platform) ? StatusCode.Unauthenticated : StatusCode.Unimplemented;
        await AssertFailsAsync(plugin, inventory, () => TestedPlugin.ReadAsync(plugin.Inventory.GetBuilds(new BuildsRequest(), headers)));
        await AssertFailsAsync(plugin, inventory, () => TestedPlugin.ReadAsync(plugin.Inventory.GetComponents(new ComponentsRequest(), headers)));
        await AssertFailsAsync(plugin, inventory, () => TestedPlugin.ReadAsync(plugin.Inventory.FindComponents(new ComponentSearchRequest(), headers)));
        await AssertFailsAsync(plugin, inventory, () => plugin.UploadAsync(new UploadHeader(), [1], headers));
        await AssertFailsAsync(plugin, inventory, async () => await plugin.Inventory.GetUploadAsync(new UploadStateRequest(), headers));
        await AssertFailsAsync(plugin, inventory, async () => await plugin.Inventory.MarkBuildAsync(new MarkBuildRequest(), headers));
        await AssertFailsAsync(plugin, findings, () => TestedPlugin.ReadAsync(plugin.Findings.GetFindings(new FindingsRequest(), headers)));
        await AssertFailsAsync(plugin, findings, async () => await plugin.Findings.FindVulnerabilityAsync(new VulnerabilityRequest(), headers));
        await AssertFailsAsync(plugin, lifecycle, () => TestedPlugin.ReadAsync(plugin.Lifecycle.GetProducts(new ProductsRequest(), headers)));
        await AssertFailsAsync(plugin, platform, () => TestedPlugin.ReadAsync(plugin.Platforms.GetRetirements(new RetirementsRequest(), headers)));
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
            // On a busy computer, the time can be over before the request reaches the source. Then there is nothing to give up, and it needs more
            foreach (var seconds in new[] { 1, 5, 25 })
            {
                await AssertFailsAsync(plugin, StatusCode.DeadlineExceeded, () => call(DateTime.UtcNow.AddSeconds(seconds)));
                await Task.WhenAny(isGivenUp, Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
                if (isGivenUp.IsCompleted)
                {
                    break;
                }
            }

            // Otherwise the requests of a slow day would add up
            Assert.True(isGivenUp.IsCompletedSuccessfully);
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
            AssertValidity(parts.Select(x => x.Validity));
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
                    case FindingsPart.PartOneofCase.Validity:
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
            var parts = await TestedPlugin.ReadAsync(plugin.Inventory.GetBuilds(new BuildsRequest { PluginId = description.Id }, TestedPlugin.Headers()));
            var builds = parts.Where(x => x.PartCase == BuildsPart.PartOneofCase.Build).Select(x => x.Build).ToList();
            AssertValidity(parts.Select(x => x.Validity));

            Assert.NotEmpty(builds);
            Assert.Equal(builds.Count, builds.Select(x => x.Id).Distinct().Count());
            Assert.All(builds, x =>
            {
                Assert.NotEmpty(x.Name);
                Assert.True((x.Kind != BuildKind.Unspecified) || (x.SbomImportedAt == null));
                Assert.True((x.Kind == BuildKind.Bundle) || (x.Containers.Count == 0));
            });
            foreach (var build in builds.Where(x => x.SbomImportedAt != null))
            {
                AssertValidity((await TestedPlugin.ReadAsync(plugin.Inventory.GetComponents(new ComponentsRequest { PluginId = description.Id, BuildId = build.Id }, TestedPlugin.Headers()))).Select(x => x.Validity));
            }

            foreach (var id in new[] { "", "../project", Guid.Empty.ToString() })
            {
                await AssertFailsAsync(plugin, StatusCode.NotFound, () => TestedPlugin.ReadAsync(plugin.Inventory.GetComponents(new ComponentsRequest { PluginId = description.Id, BuildId = id }, TestedPlugin.Headers())));
            }
        }
    }

    [Fact]
    public async Task ASearchFindsWhatTheBuildsHaveAndNeverAPartOfIt()
    {
        await using var plugin = await StartAsync();

        foreach (var id in (await DescribeAsync(plugin)).Where(x => x.Kinds.Contains(PluginKind.Inventory)).Select(x => x.Id))
        {
            var build = (await TestedPlugin.ReadAsync(plugin.Inventory.GetBuilds(new BuildsRequest { PluginId = id }, TestedPlugin.Headers()))).Select(x => x.Build).OfType<Build>().First(x => x.IsActive && (x.SbomImportedAt != null) && (x.Kind != BuildKind.Bundle));
            var component = (await TestedPlugin.ReadAsync(plugin.Inventory.GetComponents(new ComponentsRequest { PluginId = id, BuildId = build.Id }, TestedPlugin.Headers()))).Select(x => x.Component).OfType<BuildComponent>().First(x => !x.IsFile).Component;

            Task<List<ComponentSearchPart>> FindAsync(string text, int limit) =>
                TestedPlugin.ReadAsync(plugin.Inventory.FindComponents(new ComponentSearchRequest { PluginId = id, Text = text, Limit = limit }, TestedPlugin.Headers()));

            var parts = await FindAsync(component.Name, 1000);
            Assert.Equal(parts.Count - 1, parts[0].Total);
            Assert.All(parts.Skip(1), x => Assert.Equal(ComponentSearchPart.PartOneofCase.Component, x.PartCase));
            Assert.Contains(parts.Skip(1), x => (x.Component.BuildId == build.Id) && x.Component.Component.Equals(component));

            Assert.Equal(0, Assert.Single(await FindAsync("nothing-has-this-name", 1000)).Total);
            await AssertFailsAsync(plugin, StatusCode.InvalidArgument, () => FindAsync("", 1000));
            await AssertFailsAsync(plugin, StatusCode.InvalidArgument, () => FindAsync(component.Name, 0));
        }
    }

    [Fact]
    public async Task AnUploadedBuildIsThereWithWhatWasSaid()
    {
        await using var plugin = await StartAsync();

        foreach (var id in await GetInventoriesAsync(plugin))
        {
            var header = new UploadHeader { PluginId = id, Name = "invented-upload", Version = "2.0", IsNewest = true, VersionLine = "2" };
            var result = await plugin.UploadAsync(header, TestedPlugin.Sbom, TestedPlugin.Headers());

            Assert.Empty(result.Refusal);
            Assert.True(Guid.TryParse(result.UploadId, out _));
            var build = Assert.Single(await GetBuildsAsync(plugin, id), x => x.Name == header.Name);
            Assert.Equal((header.Version, true, true), (build.Version, build.IsNewest, build.IsActive));
            Assert.Equal(["2"], build.VersionLines);
            Assert.Equal(UploadState.Imported, (await plugin.Inventory.GetUploadAsync(new UploadStateRequest { PluginId = id, UploadId = result.UploadId }, TestedPlugin.Headers())).State);
        }
    }

    [Fact]
    public async Task AVmHasNoVersionAndOneBuild()
    {
        await using var plugin = await StartAsync();

        foreach (var id in await GetInventoriesAsync(plugin))
        {
            var header = new UploadHeader { PluginId = id, Name = "web-01" };
            foreach (var release in new[] { "24.04", "26.04" })
            {
                Assert.Empty((await plugin.UploadAsync(header, Encoding.UTF8.GetBytes(VmFile.Create("device", release: release)), TestedPlugin.Headers())).Refusal);
            }

            var build = Assert.Single(await GetBuildsAsync(plugin, id), x => x.Name == header.Name);
            Assert.Equal((BuildKind.Vm, "", false, true), (build.Kind, build.Version, build.IsNewest, build.IsActive));
        }
    }

    [Fact]
    public async Task ARepeatedUploadChangesOnlyTheContent()
    {
        await using var plugin = await StartAsync();

        foreach (var id in await GetInventoriesAsync(plugin))
        {
            var header = new UploadHeader { PluginId = id, Name = "invented-upload", Version = "2.0", VersionLine = "2" };
            await plugin.UploadAsync(header, TestedPlugin.Sbom, TestedPlugin.Headers());
            var build = Assert.Single(await GetBuildsAsync(plugin, id), x => x.Name == header.Name);
            await plugin.Inventory.MarkBuildAsync(new MarkBuildRequest { PluginId = id, BuildId = build.Id, Environments = { "test" }, IsActive = true }, TestedPlugin.Headers());

            await plugin.UploadAsync(new UploadHeader(header) { IsNewest = true, VersionLine = "3" }, TestedPlugin.Sbom, TestedPlugin.Headers());

            var repeated = Assert.Single(await GetBuildsAsync(plugin, id), x => x.Name == header.Name);
            Assert.False(repeated.IsNewest);
            Assert.Equal(["2"], repeated.VersionLines);
            Assert.Equal(["test"], repeated.Environments);
        }
    }

    [Theory]
    [InlineData("not an SBOM")]
    [InlineData("""{ "bomFormat": "CycloneDX", "metadata": { "component": { "type": "application" } }, "components": [] }""")]
    public async Task AnSbomThatSaysNothingIsRefused(string content)
    {
        await using var plugin = await StartAsync();

        foreach (var id in await GetInventoriesAsync(plugin))
        {
            var result = await plugin.UploadAsync(new UploadHeader { PluginId = id, Name = "invented-upload", Version = "2.0" }, System.Text.Encoding.UTF8.GetBytes(content), TestedPlugin.Headers());

            Assert.NotEmpty(result.Refusal);
            Assert.Empty(result.UploadId);
        }
    }

    [Fact]
    public async Task AnUploadWithoutAHeaderIsAnErrorAndAnUnknownOneIsReportedAsUnknown()
    {
        await using var plugin = await StartAsync();

        foreach (var id in await GetInventoriesAsync(plugin))
        {
            await AssertFailsAsync(plugin, StatusCode.InvalidArgument, () => plugin.UploadAsync(null, TestedPlugin.Sbom, TestedPlugin.Headers()));
            Assert.Equal(UploadState.Unspecified, (await plugin.Inventory.GetUploadAsync(new UploadStateRequest { PluginId = id, UploadId = "x" }, TestedPlugin.Headers())).State);
        }
    }

    [Fact]
    public async Task AMarkReplacesTheEnvironmentsAndNothingElse()
    {
        await using var plugin = await StartAsync();

        foreach (var id in await GetInventoriesAsync(plugin))
        {
            await plugin.UploadAsync(new UploadHeader { PluginId = id, Name = "invented-upload", Version = "2.0", VersionLine = "2" }, TestedPlugin.Sbom, TestedPlugin.Headers());
            var build = Assert.Single(await GetBuildsAsync(plugin, id), x => x.Name == "invented-upload");

            foreach (var (environments, isActive) in new (string[], bool)[] { (["prod", "test"], true), (["test"], true), ([], false) })
            {
                var result = await plugin.Inventory.MarkBuildAsync(new MarkBuildRequest { PluginId = id, BuildId = build.Id, Environments = { environments }, IsActive = isActive }, TestedPlugin.Headers());

                Assert.Empty(result.Refusal);
                var marked = Assert.Single(await GetBuildsAsync(plugin, id), x => x.Id == build.Id);
                Assert.Equal(environments, marked.Environments.Order());
                Assert.Equal(isActive, marked.IsActive);
                Assert.Equal(["2"], marked.VersionLines);
            }

            // Somebody who looks there sees that it is retired, and a later change takes that away
            foreach (var isClosed in new[] { true, true, false })
            {
                await plugin.Inventory.MarkBuildAsync(new MarkBuildRequest { PluginId = id, BuildId = build.Id, IsClosed = isClosed }, TestedPlugin.Headers());

                var marked = Assert.Single(await GetBuildsAsync(plugin, id), x => x.Id == build.Id);
                Assert.Equal(isClosed, marked.IsClosed);
                Assert.Equal(["2"], marked.VersionLines);
            }

            // A hub that does not say it changes nothing about it
            await plugin.Inventory.MarkBuildAsync(new MarkBuildRequest { PluginId = id, BuildId = build.Id, IsClosed = true }, TestedPlugin.Headers());
            await plugin.Inventory.MarkBuildAsync(new MarkBuildRequest { PluginId = id, BuildId = build.Id }, TestedPlugin.Headers());
            Assert.True(Assert.Single(await GetBuildsAsync(plugin, id), x => x.Id == build.Id).IsClosed);

            await AssertFailsAsync(plugin, StatusCode.InvalidArgument, async () => await plugin.Inventory.MarkBuildAsync(new MarkBuildRequest { PluginId = id, BuildId = "../project" }, TestedPlugin.Headers()));
        }
    }

    [Fact]
    public async Task AnUnknownVulnerabilityIsSaidAndAKnownOneHasItsBuilds()
    {
        await using var plugin = await StartAsync();

        foreach (var id in (await DescribeAsync(plugin)).Where(x => x.Kinds.Contains(PluginKind.CveFindings)).Select(x => x.Id))
        {
            async Task<AffectedBuilds> FindAsync(string number) => await plugin.Findings.FindVulnerabilityAsync(new VulnerabilityRequest { PluginId = id, Number = number }, TestedPlugin.Headers());

            var known = await FindAsync("cve-2026-1");
            Assert.True(known.IsKnown);
            Assert.Contains("CVE-2026-1", known.Numbers);
            Assert.NotEmpty(known.BuildIds);
            Assert.Equal(known.BuildIds.Count, known.BuildIds.Distinct().Count());

            var unknown = await FindAsync("CVE-2026-404");
            Assert.False(unknown.IsKnown);
            Assert.Empty(unknown.Numbers);
            Assert.Empty(unknown.BuildIds);
            await AssertFailsAsync(plugin, StatusCode.InvalidArgument, () => FindAsync(""));
        }
    }

    [Fact]
    public async Task EveryProductSaysWhetherItsReleasesAreSupported()
    {
        await using var plugin = await StartAsync();

        foreach (var id in (await DescribeAsync(plugin)).Where(x => x.Kinds.Contains(PluginKind.Lifecycle)).Select(x => x.Id))
        {
            var parts = await TestedPlugin.ReadAsync(plugin.Lifecycle.GetProducts(new ProductsRequest { PluginId = id }, TestedPlugin.Headers()));
            var products = parts.Where(x => x.PartCase == LifecyclePart.PartOneofCase.Product).Select(x => x.Product).ToList();

            AssertValidity(parts.Select(x => x.Validity));
            Assert.DoesNotContain(parts, x => x.PartCase == LifecyclePart.PartOneofCase.None);
            Assert.NotEmpty(products);
            Assert.Equal(products.Count, products.Select(x => x.Id).Distinct().Count());
            Assert.All(products, x =>
            {
                Assert.NotEmpty(x.Id);
                Assert.NotEmpty(x.Name);
                Assert.Equal(x.Releases.Count, x.Releases.Select(r => r.Version).Distinct().Count());
            });
            Assert.All(products.SelectMany(x => x.Releases), x =>
            {
                Assert.NotEmpty(x.Version);
                Assert.NotEmpty(x.Name);
                Assert.NotNull(x.SecuritySupport);
                foreach (var end in new[] { x.ActiveSupport, x.SecuritySupport, x.ExtendedSupport }.Where(e => e?.LastDay.Length > 0))
                {
                    Assert.True(DateOnly.TryParseExact(end.LastDay, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _));
                }
            });
        }
    }

    [Fact]
    public async Task EveryRetirementBelongsToThePlatform()
    {
        await using var plugin = await StartAsync();

        foreach (var id in (await DescribeAsync(plugin)).Where(x => x.Kinds.Contains(PluginKind.Platform)).Select(x => x.Id))
        {
            var parts = await TestedPlugin.ReadAsync(plugin.Platforms.GetRetirements(new RetirementsRequest { PluginId = id }, TestedPlugin.Headers()));
            var retirements = parts.Select(x => x.Retirement).OfType<Retirement>().ToList();

            AssertValidity(parts.Select(x => x.Validity));
            Assert.DoesNotContain(parts, x => x.PartCase == RetirementsPart.PartOneofCase.None);
            var platform = Assert.Single(parts.Select(x => x.Platform).OfType<Platform>());
            Assert.StartsWith("pkg:", platform.PurlPrefix, StringComparison.Ordinal);
            Assert.True(parts.FindIndex(x => x.Platform != null) < parts.FindIndex(x => x.Retirement != null));
            Assert.Equal(retirements.Count, retirements.Select(x => x.Id).Distinct().Count());
            Assert.All(retirements, x =>
            {
                Assert.NotEmpty(x.Id);
                Assert.NotEmpty(x.Name);
                Assert.StartsWith(platform.PurlPrefix, x.Purl, StringComparison.Ordinal);
                Assert.True((x.Link.Length == 0) || x.Link.StartsWith("https://", StringComparison.Ordinal));
                Assert.All(new[] { x.Deprecated, x.Retired, x.ReplacementSince }.OfType<Milestone>(), m => Assert.Matches(m.WhenCase == Milestone.WhenOneofCase.Release ? @"^\d+\.\d+$" : @"^\d{4}-\d\d-\d\d$", m.Release + m.Day));
            });
        }
    }

    /// <summary>Otherwise such a plugin would learn what somebody uses.</summary>
    [Fact]
    public void AQuestionAboutSupportDatesOrAPlatformNamesOnlyThePlugin()
    {
        Assert.Equal(nameof(Platforms.PlatformsClient.GetRetirements), Assert.Single(Platforms.Descriptor.Methods).Name);
        Assert.Equal("plugin_id", Assert.Single(RetirementsRequest.Descriptor.Fields.InDeclarationOrder()).Name);
        Assert.Equal(nameof(Lifecycle.LifecycleClient.GetProducts), Assert.Single(Lifecycle.Descriptor.Methods).Name);
        Assert.Equal("plugin_id", Assert.Single(ProductsRequest.Descriptor.Fields.InDeclarationOrder()).Name);
    }

    [Fact]
    public async Task EveryFixHasANumberAndAVersion()
    {
        await using var plugin = await StartAsync();
        foreach (var id in (await DescribeAsync(plugin)).Where(x => x.Kinds.Contains(PluginKind.Fixes)).Select(x => x.Id))
        {
            var parts = await TestedPlugin.ReadAsync(plugin.Fixes.GetFixes(new FixesRequest { PluginId = id }, TestedPlugin.Headers()));

            AssertValidity(parts.Select(x => x.Validity));
            var packages = parts.Select(x => x.Package).OfType<PackageFixes>().ToList();
            Assert.NotEmpty(packages);
            Assert.All(packages, x => Assert.True((x.Release.Length > 0) && (x.Name.Length > 0)));
            Assert.All(packages.SelectMany(x => x.Fixes), x => Assert.True((x.Number.Length > 0) && (x.Version.Length > 0)));
        }
    }

    /// <summary>Otherwise such a plugin would learn what somebody uses.</summary>
    [Fact]
    public void AQuestionAboutFixesSaysNothingAboutWhatSomebodyUses()
    {
        Assert.Equal(nameof(Fixes.FixesClient.GetFixes), Assert.Single(Fixes.Descriptor.Methods).Name);
        Assert.Equal(["plugin_id", "maximum_age"], FixesRequest.Descriptor.Fields.InDeclarationOrder().Select(x => x.Name));
    }

    // A plugin that somebody else wrote can leave it out. Ours never do
    private static void AssertValidity(IEnumerable<Validity?> parts)
    {
        var validity = Assert.Single(parts.OfType<Validity>());
        Assert.InRange(validity.ValidFor.ToTimeSpan(), TimeSpan.FromSeconds(1), TimeSpan.FromDays(30));
    }

    private static async Task<IReadOnlyList<PluginDescription>> DescribeAsync(TestedPlugin plugin) =>
        (await plugin.Host.DescribeAsync(new DescribeRequest(), TestedPlugin.Headers(), cancellationToken: TestContext.Current.CancellationToken)).Plugins;

    private static async Task<IReadOnlyList<string>> GetInventoriesAsync(TestedPlugin plugin) => [.. (await DescribeAsync(plugin)).Where(x => x.Kinds.Contains(PluginKind.Inventory)).Select(x => x.Id)];

    private static async Task<List<Build>> GetBuildsAsync(TestedPlugin plugin, string id) =>
        [.. (await TestedPlugin.ReadAsync(plugin.Inventory.GetBuilds(new BuildsRequest { PluginId = id }, TestedPlugin.Headers()))).Select(x => x.Build).OfType<Build>()];

    /// <summary>Every call that uses the source, for the kinds that the plugins in this container have.</summary>
    private static async Task<IReadOnlyList<Func<DateTime?, Task>>> GetCallsAsync(TestedPlugin plugin, string? otherId = null)
    {
        var result = new List<Func<DateTime?, Task>>();
        foreach (var description in await DescribeAsync(plugin))
        {
            var id = otherId ?? description.Id;
            if (description.Kinds.Contains(PluginKind.Inventory))
            {
                var build = (await TestedPlugin.ReadAsync(plugin.Inventory.GetBuilds(new BuildsRequest { PluginId = description.Id }, TestedPlugin.Headers()))).Select(x => x.Build).OfType<Build>().First(x => x.SbomImportedAt != null).Id;
                result.Add(x => TestedPlugin.ReadAsync(plugin.Inventory.GetBuilds(new BuildsRequest { PluginId = id }, TestedPlugin.Headers(), x)));
                result.Add(x => TestedPlugin.ReadAsync(plugin.Inventory.GetComponents(new ComponentsRequest { PluginId = id, BuildId = build }, TestedPlugin.Headers(), x)));
                result.Add(x => TestedPlugin.ReadAsync(plugin.Inventory.FindComponents(new ComponentSearchRequest { PluginId = id, Text = "example", Limit = 10 }, TestedPlugin.Headers(), x)));
                result.Add(x => plugin.UploadAsync(new UploadHeader { PluginId = id, Name = "invented", Version = "1" }, TestedPlugin.Sbom, TestedPlugin.Headers(), x));
                result.Add(async x => await plugin.Inventory.GetUploadAsync(new UploadStateRequest { PluginId = id, UploadId = Guid.NewGuid().ToString() }, TestedPlugin.Headers(), x));
                result.Add(async x => await plugin.Inventory.MarkBuildAsync(new MarkBuildRequest { PluginId = id, BuildId = build, IsActive = true }, TestedPlugin.Headers(), x));
            }

            if (description.Kinds.Contains(PluginKind.CveFindings))
            {
                result.Add(x => TestedPlugin.ReadAsync(plugin.Findings.GetFindings(new FindingsRequest { PluginId = id }, TestedPlugin.Headers(), x)));
                result.Add(async x => await plugin.Findings.FindVulnerabilityAsync(new VulnerabilityRequest { PluginId = id, Number = "CVE-2026-1" }, TestedPlugin.Headers(), x));
            }

            if (description.Kinds.Contains(PluginKind.Lifecycle))
            {
                result.Add(x => TestedPlugin.ReadAsync(plugin.Lifecycle.GetProducts(new ProductsRequest { PluginId = id }, TestedPlugin.Headers(), x)));
            }

            if (description.Kinds.Contains(PluginKind.Fixes))
            {
                result.Add(x => TestedPlugin.ReadAsync(plugin.Fixes.GetFixes(new FixesRequest { PluginId = id }, TestedPlugin.Headers(), x)));
            }

            if (description.Kinds.Contains(PluginKind.Platform))
            {
                result.Add(x => TestedPlugin.ReadAsync(plugin.Platforms.GetRetirements(new RetirementsRequest { PluginId = id }, TestedPlugin.Headers(), x)));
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
