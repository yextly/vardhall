using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>What an exception for a product without support moves out of the list, for whom and until when. Today is 2026-01-01.</summary>
public sealed class ExceptionTests : IAsyncLifetime
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vardhall-").FullName;
    private SignInHost _host = null!;
    private Visitor _administrator = null!;

    private DateOnly Today => DateOnly.FromDateTime(_host.Time.Now.UtcDateTime);

    private ExceptionRequest Good => new("quill", "1", ["east"], false, ExceptionCause.Obligation, " C-17 ", " Ada ", " Not reachable from outside ", Today.AddYears(3), Today.AddMonths(6));

    public async ValueTask InitializeAsync()
    {
        var file = Path.Combine(_folder, "own.json");
        await File.WriteAllTextAsync(file, """
            { "result": [{ "name": "quill", "label": "Quill", "identifiers": [{ "type": "purl", "id": "pkg:nuget/Quill" }], "releases": [
              { "name": "1", "isEol": true, "eolFrom": "2025-06-30" },
              { "name": "3", "isEol": false, "eolFrom": "2026-02-15" },
              { "name": "2", "isEol": false, "eolFrom": "2030-06-30" }] },
              { "name": "umbra", "label": "Umbra Linux", "category": "os", "releases": [{ "name": "1", "isEol": true, "eolFrom": "2025-06-30" }] }] }
            """, TestContext.Current.CancellationToken);
        _host = await SignInHost.StartAsync("--support-dates", file);
        (_administrator, _) = await _host.SignInFirstAsync();
    }

    public async ValueTask DisposeAsync()
    {
        // Null when there is no database, and the test was skipped
        await (_host?.DisposeAsync() ?? ValueTask.CompletedTask);
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task AnotherEnvironmentWithTheSameBuildStaysOpen()
    {
        AddBuild("Orders", "1", tags: ["env:east", "env:west"]);

        await MakeAsync(Good);

        var open = Assert.Single((await GetListAsync("&use=InUse&toFix=true")).Items);
        Assert.Equal((null, 1), (open.Tolerated, open.Environments));
        var list = await GetListAsync("&use=InUse&tolerated=true");
        var tolerated = Assert.Single(list.Items);
        Assert.Equal((new ExceptionMark(ExceptionCause.Obligation, Today.AddMonths(6)), 1, SupportState.Ended), (tolerated.Tolerated, tolerated.Environments, tolerated.State));
        // Together they are all the entries
        Assert.Equal((1, 1), (list.Counts![SupportState.Ended], list.Tolerated));
        Assert.Equal(2, (await GetListAsync("")).Items.Count);

        var detail = await GetDetailAsync();
        Assert.Equal(["east"], detail.ToleratedIn);
        Assert.Equal(2, detail.Summary.Environments);
        var exception = Assert.Single(detail.Exceptions);
        Assert.Equal(("C-17", "Ada", "Not reachable from outside", "admin", true), (exception.Reference, exception.Responsible, exception.Measures, exception.MadeBy, exception.IsNeeded));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task TheNewestBuildStaysOpenUnlessTheExceptionIsForEverywhere(bool isEverywhere, int expected)
    {
        AddBuild("Orders", "1", isLatest: true, tags: "env:east");

        await MakeAsync(isEverywhere ? Good with { Environments = [], IsEverywhere = true } : Good);

        Assert.Empty((await GetListAsync("&use=InUse&toFix=true")).Items);
        Assert.Equal(expected, (await GetListAsync("&use=Newest&toFix=true")).Items.Count);
        Assert.Single((await GetListAsync("&use=InUse&tolerated=true")).Items);
    }

    [Theory]
    [InlineData(10, 200)]
    [InlineData(200, 10)]
    public async Task EverythingIsOpenAgainAfterTheReviewOrTheEnd(int required, int review)
    {
        AddBuild("Orders", "1", tags: "env:east");
        await MakeAsync(Good with { RequiredUntil = Today.AddDays(required), ReviewOn = Today.AddDays(review) });
        var visitor = _host.CreateVisitor();
        // Sessions end after eight hours, so somebody else looks
        visitor.Key = (await _administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest("reader", KeyPurpose.Read, Today.AddDays(30)))).Key;
        var last = Today.AddDays(10);

        _host.Time.Now = new DateTimeOffset(last, new TimeOnly(23, 59), TimeSpan.Zero);
        Assert.Equal(1, (await GetListAsync("", visitor)).Tolerated);

        _host.Time.Now += TimeSpan.FromMinutes(2);
        var list = await GetListAsync("", visitor);
        Assert.Equal((0, 1), (list.Tolerated, list.Counts![SupportState.Ended]));
        Assert.Equal(ExceptionState.Ended, Assert.Single((await visitor.GetAsync<Answer<IReadOnlyList<ExceptionInfo>>>("GET", "api/exceptions")).Content).State);
    }

    [Fact]
    public async Task ThePageOfABuildSaysWhereItIsStillOpen()
    {
        var build = AddBuild("Orders", "1", tags: ["env:east", "env:west"]);
        async Task<BuildSupportRow> GetRowAsync() => Assert.Single((await GetAsync<BuildDetail>($"builds/{build["uuid"]}")).Support!.Rows);
        var none = await GetRowAsync();
        Assert.Equal((null, 0, false), (none.Tolerated, none.OpenIn.Count, none.IsOpenForNext));

        await MakeAsync(Good);
        var partly = await GetRowAsync();
        Assert.Null(partly.Tolerated);
        Assert.Equal(["west"], partly.OpenIn);

        await MakeAsync(Good with { Environments = ["WEST"], Cause = ExceptionCause.NoReplacement, ReviewOn = Today.AddDays(10) });
        var row = await GetRowAsync();
        // The first one that ends
        Assert.Equal(new ExceptionMark(ExceptionCause.NoReplacement, Today.AddDays(10)), row.Tolerated);
        Assert.Empty(row.OpenIn);
        Assert.Equal(SupportState.Ended, row.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANewestBuildIsToleratedWhereItRunsAndStillOpenForTheNextDelivery(bool isEverywhere)
    {
        var build = AddBuild("Orders", "1", isLatest: true, tags: "env:east");
        await MakeAsync(isEverywhere ? Good with { Environments = [], IsEverywhere = true } : Good);

        var row = Assert.Single((await GetAsync<BuildDetail>($"builds/{build["uuid"]}")).Support!.Rows);

        Assert.Equal((true, !isEverywhere, 0), (row.Tolerated != null, row.IsOpenForNext, row.OpenIn.Count));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task TheNewestBuildNeedsOnlyAnExceptionForEverywhere(bool isEverywhere, bool isNeeded)
    {
        var old = AddBuild("Orders", "1", tags: "env:east");
        AddBuild("Orders", "2", isLatest: true);
        await MakeAsync(isEverywhere ? Good with { Environments = [], IsEverywhere = true } : Good);

        old["tags"] = new JsonArray();
        _host.Time.Now += HubReader.Lifetime + TimeSpan.FromSeconds(1);

        Assert.Equal(isNeeded, Assert.Single(await GetAllAsync()).IsNeeded);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, false)]
    public async Task AFailedUploadOfTheNewestBuildCanStillNeedIt(bool isEverywhere, bool? expected)
    {
        var old = AddBuild("Orders", "1", tags: "env:east");
        await MakeAsync(isEverywhere ? Good with { Environments = [], IsEverywhere = true } : Good);

        old["tags"] = new JsonArray();
        _host.Hub.AddBuild("APPLICATION", "Orders", "2", latest: true).Remove("lastBomImport");
        _host.Time.Now += HubReader.Lifetime + TimeSpan.FromSeconds(1);

        Assert.Equal(expected, Assert.Single(await GetAllAsync()).IsNeeded);
    }

    [Fact]
    public async Task ItCoversTheVulnerabilitiesOnlyWhereItCounts()
    {
        AddFinding(AddBuild("Orders", "1", tags: ["env:east", "env:west"]), "CVE-2026-1", "CRITICAL");
        await MakeAsync(Good);

        var open = await GetFindingsAsync("&use=InUse");
        Assert.Equal((1, 1), (Assert.Single(open.Items).Environments, open.Covered));
        Assert.Empty(open.Items[0].Exceptions);
        Assert.Empty((await GetFindingsAsync("&environment=east")).Items);
        Assert.Single((await GetFindingsAsync("&environment=WEST")).Items);
        var covered = Assert.Single((await GetFindingsAsync("&use=InUse&covered=true")).Items);
        Assert.Equal(1, covered.Environments);
        Assert.Equal(new ExceptionCover("quill", "1", "Quill 1", ExceptionCause.Obligation, Today.AddMonths(6)), Assert.Single(covered.Exceptions));
        Assert.Equal([("east", 0), ("west", 1)], (await GetAsync<IReadOnlyList<EnvironmentSummary>>("environments")).Select(x => (x.Name, x.Findings!.Value)));

        await MakeAsync(Good with { Environments = ["west"] });

        Assert.Empty((await GetFindingsAsync("")).Items);
        var overview = await GetAsync<Overview>("overview");
        Assert.Equal((0, 1), (overview.FindingsInUse, overview.CoveredInUse));
    }

    [Fact]
    public async Task WhatIsCoveredIsNamedAlsoWhenTheRestIsNotKnown()
    {
        AddFinding(AddBuild("Orders", "1", tags: "env:east"), "CVE-2026-1", likelihood: 0.01);
        var failed = _host.Hub.AddBuild("CONTAINER", "registry.example.com/shop", "1", tags: "env:east");
        failed["classifier"] = null;
        failed["lastBomImport"] = null;
        await MakeAsync(Good);

        var list = await GetFindingsAsync("&use=InUse");

        Assert.Null(list.Counts);
        Assert.Equal(1, list.Covered);
    }

    [Theory]
    [InlineData(false, 0.099, 0)]
    [InlineData(false, 0.1, 1)]
    [InlineData(false, null, 1)]
    [InlineData(true, null, 1)]
    public async Task WhatAttackersUseOrAreLikelyToUseStaysOpen(bool isExploited, double? likelihood, int expected)
    {
        AddFinding(AddBuild("Orders", "1", tags: "env:east"), "CVE-2026-1", isExploited: isExploited, likelihood: likelihood);
        await MakeAsync(Good);

        var list = await GetFindingsAsync("");

        Assert.Equal((expected, 1 - expected), (list.Total, list.Covered));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhatAttackersUsedStaysOpenAlsoWhenTheSourceForgetsIt(bool isUndone)
    {
        AddFinding(AddBuild("Orders", "1", tags: "env:east"), "CVE-2026-1", likelihood: 0.01);
        await MakeAsync(Good);
        var risk = new DecisionRequest("CVE-2026-1", "pkg:nuget/Quill@1.0", DecisionKind.RiskAccepted, DecisionScope.Everywhere, null, "x", Today);
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync("api/decisions", risk));
        foreach (var isExploited in new[] { true, false })
        {
            Assert.Single(_host.Hub.Findings)["vulnerability"]!["isKev"] = isExploited;
            _host.Time.Now += HubReader.Lifetime + TimeSpan.FromSeconds(1);

            var list = await GetFindingsAsync("");
            Assert.Equal((1, 0, 1), (list.Total, list.Covered, Assert.Single(list.Items).Environments));
        }

        const string Address = "vulnerability?vulnerability=CVE-2026-1&component=pkg%3Anuget%2FQuill%401.0";
        var detail = await GetAsync<FindingDetail>(Address);
        Assert.True(detail.IsKeptOpen);
        var visitor = _administrator;
        if (isUndone)
        {
            Assert.Equal(HttpStatusCode.NoContent, (await _administrator.SendAsync("DELETE", $"api/decisions/{Assert.Single(detail.Decisions).Id}")).Status);
        }
        else
        {
            // A session lasts eight hours
            _host.Time.Now += TimeSpan.FromHours(7);
            (visitor, _, _) = await _host.AddAsync(_administrator, "vera", Role.Viewer);
            _host.Time.Now = new DateTimeOffset(Today.AddDays(1), new TimeOnly(0, 1), TimeSpan.Zero);
        }

        detail = (await visitor.GetAsync<Answer<FindingDetail>>("GET", $"api/{Address}")).Content;
        Assert.Equal((isUndone ? DecisionState.Undone : DecisionState.Ended, true), (Assert.Single(detail.Decisions).State, detail.IsKeptOpen));
        var last = (await visitor.GetAsync<Answer<FindingList>>("GET", "api/vulnerabilities?take=100")).Content;
        Assert.Equal((1, 0), (last.Total, last.Covered));
    }

    [Fact]
    public async Task WhatAttackersUseStaysOpenAlsoUnderAnotherNumber()
    {
        var build = AddBuild("Orders", "1", tags: "env:east");
        var component = _host.Hub.AddComponent(build, "Quill", "1.0", "pkg:nuget/Quill@1.0");
        _host.Hub.AddFinding(build, component, "CVE-2026-1", alias: new JsonObject { ["cveId"] = "CVE-2026-1", ["ghsaId"] = "GHSA-aaaa-bbbb-cccc" }, isExploited: true, likelihood: 0.001);
        // This source does not know the other number
        _host.Hub.AddFinding(build, component, "GHSA-aaaa-bbbb-cccc", source: "GITHUB", likelihood: 0.001);
        await MakeAsync(Good);

        var list = await GetFindingsAsync("");

        Assert.Equal((2, 0), (list.Total, list.Covered));
    }

    [Fact]
    public async Task WhatAttackersUseStaysOpenAlsoWhenAThirdSourceKnowsBothNumbers()
    {
        var build = AddBuild("Orders", "1", tags: "env:east");
        var component = _host.Hub.AddComponent(build, "Quill", "1.0", "pkg:nuget/Quill@1.0");
        // The last one is linked with the first one only by the one between them
        _host.Hub.AddFinding(build, component, "GHSA-aaaa-bbbb-cccc", source: "GITHUB", likelihood: 0.001);
        _host.Hub.AddFinding(build, component, "OSV-2026-1", source: "OSV", alias: new JsonObject { ["cveId"] = "CVE-2026-1", ["ghsaId"] = "GHSA-aaaa-bbbb-cccc" }, likelihood: 0.001);
        _host.Hub.AddFinding(build, component, "CVE-2026-1", isExploited: true, likelihood: 0.001);
        AddFinding(build, "CVE-2026-2");
        await MakeAsync(Good);

        var list = await GetFindingsAsync("");

        // The two with the same CVE number are one entry
        Assert.Equal((2, 1), (list.Total, list.Covered));
    }

    [Fact]
    public async Task OneSourceWithALikelihoodIsEnough()
    {
        var build = AddBuild("Orders", "1", tags: "env:east");
        AddFinding(build, "CVE-2026-1");
        _host.Hub.AddFinding(build, _host.Hub.AddComponent(build, "Quill", "1.0", "pkg:nuget/Quill@1.0"), "GHSA-aaaa-bbbb-cccc", source: "GITHUB", alias: new JsonObject { ["cveId"] = "CVE-2026-1", ["ghsaId"] = "GHSA-aaaa-bbbb-cccc" });
        await MakeAsync(Good);

        var list = await GetFindingsAsync("");

        Assert.Equal((0, 1), (list.Total, list.Covered));
    }

    [Fact]
    public async Task TheLikelihoodOfAnAdvisoryForTwoCveNumbersIsNotTheOneOfEach()
    {
        const string Advisory = "GHSA-aaaa-bbbb-cccc";
        var build = AddBuild("Orders", "1", tags: "env:east");
        var finding = _host.Hub.AddFinding(build, _host.Hub.AddComponent(build, "Quill", "1.0", "pkg:nuget/Quill@1.0"), Advisory, source: "GITHUB", alias: new JsonObject { ["cveId"] = "CVE-2026-1", ["ghsaId"] = Advisory }, likelihood: 0.001);
        finding["vulnerability"]!["aliases"]!.AsArray().Add(new JsonObject { ["cveId"] = "CVE-2026-2", ["ghsaId"] = Advisory });
        AddFinding(build, "CVE-2026-2");
        await MakeAsync(Good);

        // Only the second one has a record with a likelihood of its own
        Assert.Equal(["CVE-2026-1"], (await GetFindingsAsync("")).Items.Select(x => x.Vulnerability));
    }

    /// <summary>The reason for the ranges. Whatever an administrator chooses, neither an exception nor a rule hides it.</summary>
    [Fact]
    public async Task NoLimitHidesWhatAttackersUseOrWhatNobodyRated()
    {
        var build = AddBuild("Orders", "1", tags: "env:east");
        var quill = _host.Hub.AddComponent(build, "Quill", "1.0", "pkg:nuget/Quill@1.0");
        // Without support, and without anything about support
        foreach (var component in new[] { quill, _host.Hub.AddComponent(build, "Ink", "1.0", "pkg:nuget/Ink@1.0") })
        {
            _host.Hub.AddFinding(build, component, "CVE-2026-1", "LOW", likelihood: 0.001, isExploited: true);
            _host.Hub.AddFinding(build, component, "CVE-2026-2", "LOW", likelihood: null);
            _host.Hub.AddFinding(build, component, "CVE-2026-3", "LOW", likelihood: 0.001)["vulnerability"]!["isKev"] = null;
            _host.Hub.AddFinding(build, component, "CVE-2026-4", "LOW", likelihood: 0.2);
            _host.Hub.AddFinding(build, component, "CVE-2026-5", "LOW", likelihood: 0.0009);
        }

        await MakeAsync(Good);
        Assert.Equal(HttpStatusCode.NoContent, (await _administrator.SendAsync("PUT", $"api/rules/{RuleKind.LowRisk}", new RuleChange(CheckMode.On))).Status);
        var everything = new RuleScope { Effect = RuleEffect.SetAside, HighestSeverity = Severity.Critical, ComponentNames = ["Quill", "Ink"], IsEverywhere = true };
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync("api/rules/own", new OwnRuleRequest { Name = "Everything", Reason = "x", Scope = everything }));
        var rule = Assert.Single(await GetAsync<IReadOnlyList<OwnRuleInfo>>("rules/own"));
        Assert.Equal(HttpStatusCode.NoContent, (await _administrator.SendAsync("PUT", $"api/rules/own/{rule.Id}/mode", new OwnRuleChange(CheckMode.On, rule.Version))).Status);

        string[] likelihoods = [LimitNames.UrgentLikelihood, LimitNames.SevereLikelihood, LimitNames.LowRiskLikelihood];
        var allowed = 0;
        for (var choice = 0; choice < 8; choice++)
        {
            var limits = LimitCatalog.All.Select(x => (x.Name, Array.IndexOf(likelihoods, x.Name) is var i && (i >= 0) && ((choice >> i) % 2 == 0) ? x.Minimum : x.Maximum)).ToArray();
            var (status, body) = await SignInHost.SendLimitsAsync(_administrator, limits);
            if ((choice % 2 == 0) && (choice != 0))
            {
                Assert.True(status == HttpStatusCode.BadRequest, $"{choice}: {status} {body}");
                continue;
            }

            Assert.True(status == HttpStatusCode.NoContent, $"{choice}: {status} {body}");
            allowed++;
            var open = (await GetFindingsAsync("")).Items.Select(x => $"{x.ComponentName} {x.Vulnerability}").Order(StringComparer.Ordinal);
            Assert.Equal(["Ink CVE-2026-1", "Ink CVE-2026-2", "Ink CVE-2026-3", "Ink CVE-2026-4", "Quill CVE-2026-1", "Quill CVE-2026-2", "Quill CVE-2026-3", "Quill CVE-2026-4"], open);
        }

        Assert.Equal(5, allowed);
    }

    /// <summary>The clock stands still, so a change counts at once.</summary>
    [Fact]
    public async Task WhatIsUrgentFollowsItsLimit()
    {
        AddFinding(AddBuild("Orders", "1", tags: "env:east"), "CVE-2026-1", "LOW", likelihood: 0.06);
        await MakeAsync(Good);
        var list = await GetFindingsAsync("");
        Assert.Equal((0, 1), (list.Total, list.Covered));

        await SignInHost.SetLimitsAsync(_administrator, (LimitNames.UrgentLikelihood, 6));
        list = await GetFindingsAsync("");
        Assert.Equal((1, 0, 1), (list.Total, list.Covered, list.Urgent));
        Assert.True(Assert.Single(list.Items).IsUrgent);

        await SignInHost.SetLimitsAsync(_administrator, (LimitNames.UrgentLikelihood, 6.01m));
        list = await GetFindingsAsync("");
        Assert.Equal((0, 1), (list.Total, list.Covered));
    }

    [Fact]
    public async Task VulnerabilitiesAreCoveredOnlyAfterTheEndOfTheSupport()
    {
        var build = _host.Hub.AddBuild("APPLICATION", "Orders", "1", tags: "env:east");
        _host.Hub.AddFinding(build, _host.Hub.AddComponent(build, "Quill", "3.0", "pkg:nuget/Quill@3.0"), "CVE-2026-1", likelihood: 0.001);
        await MakeAsync(Good with { Line = "3" });

        Assert.Equal(1, (await GetListAsync("")).Tolerated);
        var list = await GetFindingsAsync("");
        Assert.Equal((1, 0), (list.Total, list.Covered));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task TheVulnerabilitiesOfTheNewestBuildStayOpenUnlessTheExceptionIsForEverywhere(bool isEverywhere, int expected)
    {
        var build = AddBuild("Orders", "1", isLatest: true, tags: "env:east");
        AddFinding(build, "CVE-2026-1");
        await MakeAsync(isEverywhere ? Good with { Environments = [], IsEverywhere = true } : Good);

        Assert.Empty((await GetFindingsAsync("&use=InUse")).Items);
        Assert.Equal(expected, (await GetFindingsAsync("&use=Newest")).Items.Count);
        Assert.Single((await GetFindingsAsync("&use=InUse&covered=true")).Items);
        var product = Assert.Single((await GetAsync<ProductList>("products")).Applications);
        Assert.Equal((0, expected), (product.FindingsInUse, product.FindingsInNewest));
        var component = Assert.Single((await GetAsync<BuildDetail>($"builds/{build["uuid"]}")).Components, x => x.Name == "Quill");
        Assert.Equal((isEverywhere ? CheckResult.Covered : CheckResult.Found, expected, 1 - expected), (component.Result, component.Findings.Count, component.Covered.Count));
    }

    /// <summary>It has only one SBOM, so that one is the newest.</summary>
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task AVmStaysOpenAsTheNewestBuildDoes(bool isEverywhere, int expected)
    {
        var vm = _host.Hub.AddBuild("DEVICE", "web-01", "(vm)");
        var system = _host.Hub.AddComponent(vm, "umbra", "1", null);
        system["classifier"] = "OPERATING_SYSTEM";
        _host.Hub.AddFinding(vm, system, "CVE-2026-1", likelihood: 0.001);
        var application = _host.Hub.AddBuild("APPLICATION", "Orders", "1", tags: "env:east");
        _host.Hub.AddComponent(application, "umbra", "1", null)["classifier"] = "OPERATING_SYSTEM";
        var request = Good with { Product = "umbra" };
        await MakeAsync(isEverywhere ? request with { Environments = [], IsEverywhere = true } : request);

        Assert.Equal(expected, (await GetListAsync("&use=Newest&toFix=true")).Items.Count);
        Assert.Equal(expected, (await GetFindingsAsync("&use=Newest")).Items.Count);
        var row = Assert.Single((await GetAsync<BuildDetail>($"builds/{vm["uuid"]}")).Support!.Rows);
        Assert.Equal((SupportState.Ended, isEverywhere), (row.State, row.Tolerated != null));
    }

    /// <summary>The next SBOM replaces this one everywhere, so it is not finished where it is.</summary>
    [Fact]
    public async Task ALinkedVmStaysOpenAsTheNewestBuildDoes()
    {
        var vm = _host.Hub.AddBuild("DEVICE", "web-01", "(vm)");
        var system = _host.Hub.AddComponent(vm, "umbra", "1", null);
        system["classifier"] = "OPERATING_SYSTEM";
        _host.Hub.AddFinding(vm, system, "CVE-2026-1", likelihood: 0.001);
        var mark = (await _administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest("tests mark", KeyPurpose.Mark, new DateOnly(2026, 6, 1)))).Key;
        await new VardhallClient(_host.Client, _host.Client.BaseAddress!, mark).LinkAsync(new LinkRequest { Place = "environments/east", Paths = ["vms/web-01"] }, isLinking: true, TestContext.Current.CancellationToken);
        await MakeAsync(Good with { Product = "umbra" });

        Assert.Single((await GetListAsync("&use=Newest&toFix=true")).Items);
        Assert.Single((await GetFindingsAsync("&use=Newest")).Items);
        Assert.Empty((await GetFindingsAsync("&environment=east")).Items);
        Assert.True(Assert.Single((await GetAsync<BuildDetail>($"builds/{vm["uuid"]}")).Support!.Rows).IsOpenForNext);
    }

    /// <summary>The list counts one environment, and the exception still has to say where it counts.</summary>
    [Fact]
    public async Task AnExceptionCanNameTheVmsInsideOfAnEnvironment()
    {
        AddBuild("Orders", "1");
        var mark = (await _administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest("tests mark", KeyPurpose.Mark, new DateOnly(2026, 6, 1)))).Key;
        var client = new VardhallClient(_host.Client, _host.Client.BaseAddress!, mark);
        await client.LinkAsync(new LinkRequest { Place = "vms/web-01", Paths = ["applications/Orders/1"] }, isLinking: true, TestContext.Current.CancellationToken);
        await client.LinkAsync(new LinkRequest { Place = "environments/east", Paths = ["vms/web-01"] }, isLinking: true, TestContext.Current.CancellationToken);

        var detail = await GetDetailAsync();
        Assert.Equal((1, "east", "web-01"), (detail.Summary.Environments, Assert.Single(detail.Usage).Environment, Assert.Single(detail.VmsInside)));
        await MakeAsync(Good with { Environments = ["east"] });
        Assert.Equal(1, Assert.Single((await GetListAsync("&use=InUse&toFix=true")).Items).Environments);

        await MakeAsync(Good with { Environments = ["web-01"] });
        Assert.Empty((await GetListAsync("&use=InUse&toFix=true")).Items);
        Assert.Equal(["east", "web-01"], (await GetDetailAsync()).ToleratedIn);
    }

    [Fact]
    public async Task TheOtherComponentsOfTheBuildStayOpen()
    {
        var build = AddBuild("Orders", "1", tags: "env:east");
        AddFinding(build, "CVE-2026-1");
        _host.Hub.AddFinding(build, _host.Hub.AddComponent(build, "Ink", "1.0", "pkg:nuget/Ink@1.0"), "CVE-2026-1", isExploited: false);
        await MakeAsync(Good);

        Assert.Equal("Ink", Assert.Single((await GetFindingsAsync("")).Items).ComponentName);
    }

    [Fact]
    public async Task TheVulnerabilitiesAreOpenAgainAfterTheEnd()
    {
        AddFinding(AddBuild("Orders", "1", tags: "env:east"), "CVE-2026-1");
        await MakeAsync(Good);
        Assert.Empty((await GetFindingsAsync("")).Items);

        await _administrator.SendAsync("DELETE", $"api/exceptions/{Assert.Single(await GetAllAsync()).Id}");

        var list = await GetFindingsAsync("");
        Assert.Equal((1, 0), (list.Total, list.Covered));
    }

    [Fact]
    public async Task ThePageOfAVulnerabilitySaysWhatCoversIt()
    {
        AddFinding(AddBuild("Orders", "1", tags: "env:east"), "CVE-2026-1");
        AddFinding(AddBuild("Orders", "2", isLatest: true), "CVE-2026-1");
        await MakeAsync(Good);
        var key = Assert.Single((await GetFindingsAsync("")).Items).Component;

        var detail = await GetAsync<FindingDetail>($"vulnerability?vulnerability=CVE-2026-1&component={Uri.EscapeDataString(key)}");

        Assert.Equal([("1", true), ("2", false)], detail.Builds.Select(x => (x.Build.Version, x.IsCovered)));
        Assert.Equal("Quill 1", Assert.Single(detail.Summary.Exceptions).Name);
        Assert.Equal(1, detail.Summary.Environments);
    }

    /// <summary>It is held in one environment and open in the other. The list of what an exception holds says nothing about a rule.</summary>
    [Fact]
    public async Task ItComesBeforeARuleWhereItCounts()
    {
        AddFinding(AddBuild("Orders", "1", tags: ["env:east", "env:west"]), "CVE-2026-1");
        await MakeAsync(Good);
        var rule = new OwnRuleRequest { Name = "Mine", Reason = "x", Scope = new() { Effect = RuleEffect.Urgent, ComponentNames = ["quill"], IsEverywhere = true } };
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync("api/rules/own", rule));
        var stored = Assert.Single((await _administrator.GetAsync<Answer<IReadOnlyList<OwnRuleInfo>>>("GET", "api/rules/own")).Content);
        Assert.Equal(1, stored.Counts!.Matching);
        Assert.Equal(HttpStatusCode.NoContent, (await _administrator.SendAsync("PUT", $"api/rules/own/{stored.Id}/mode", new OwnRuleChange(CheckMode.On, stored.Version))).Status);

        var open = Assert.Single((await GetFindingsAsync("")).Items);
        Assert.Equal((true, 1), (open.IsUrgent, open.Rules.Count));
        var covered = await GetFindingsAsync("&covered=true");
        Assert.Equal((false, 0, 0), (Assert.Single(covered.Items).IsUrgent, covered.Items[0].Rules.Count, covered.Urgent));
    }

    [Fact]
    public async Task AReviewKeepsItAndItsHistory()
    {
        AddBuild("Orders", "1", tags: "env:east");
        await MakeAsync(Good);
        var id = Assert.Single(await GetAllAsync()).Id;
        var address = $"api/exceptions/{id}/review";

        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync(address, new ExceptionReview(" ", Today.AddDays(1))));
        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync(address, new ExceptionReview("Still true", Today.AddYears(1).AddDays(1))));
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(address, new ExceptionReview(" Still true ", Today.AddYears(1))));
        Assert.Equal(HttpStatusCode.NotFound, await SendAsync(address, new ExceptionReview("Again", Today.AddYears(1))));

        var all = await GetAllAsync();
        Assert.Equal([ExceptionState.Active, ExceptionState.Reviewed], all.Select(x => x.State));
        Assert.Equal(("Still true", Today.AddYears(1), "Ada", Today.AddYears(3)), (all[0].Note, all[0].ReviewOn, all[0].Responsible, all[0].RequiredUntil));
        Assert.Equal(1, (await GetListAsync("")).Tolerated);
    }

    [Fact]
    public async Task AnEndedOneStaysReadable()
    {
        AddBuild("Orders", "1", tags: "env:east");
        await MakeAsync(Good);
        Assert.Equal(HttpStatusCode.Conflict, await SendAsync("api/exceptions", Good with { Environments = ["EAST"] }));
        Assert.Equal(HttpStatusCode.Conflict, await SendAsync("api/exceptions", Good with { Environments = ["east"], Cause = ExceptionCause.NoReplacement }));
        var id = Assert.Single(await GetAllAsync()).Id;

        Assert.Equal(HttpStatusCode.NoContent, (await _administrator.SendAsync("DELETE", $"api/exceptions/{id}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await _administrator.SendAsync("DELETE", $"api/exceptions/{id}")).Status);

        var ended = Assert.Single(await GetAllAsync());
        Assert.Equal((ExceptionState.Withdrawn, "admin"), (ended.State, ended.EndedBy));
        Assert.Equal(0, (await GetListAsync("")).Tolerated);
        Assert.Equal(
            ["Ended an exception: Quill 1, east", "Made an exception, until 2026-07-01: Quill 1, east"],
            (await _administrator.GetAsync<AuditPage>("GET", "api/audit")).Lines.Where(x => x.Action.Contains("exception", StringComparison.Ordinal)).Select(x => $"{x.Action}: {x.Subject}"));
    }

    [Fact]
    public async Task ItIsNoLongerNeededWhenTheEnvironmentHasMovedOn()
    {
        var old = AddBuild("Orders", "1", tags: "env:east");
        AddBuild("Billing", "1", tags: "env:west");
        await MakeAsync(Good);

        old["tags"] = new JsonArray();
        _host.Time.Now += HubReader.Lifetime + TimeSpan.FromSeconds(1);

        var exception = Assert.Single(await GetAllAsync());
        Assert.Equal((false, true), (exception.IsNeeded, exception.HasPage));
        Assert.Empty((await GetDetailAsync()).ToleratedIn);
    }

    [Theory]
    [InlineData("east", null)]
    [InlineData("west", false)]
    public async Task ItCanBeNeededWhileSomethingThereHasNoSbom(string environment, bool? expected)
    {
        var old = AddBuild("Orders", "1", tags: "env:east");
        AddBuild("Billing", "1", tags: "env:west");
        await MakeAsync(Good);

        old["tags"] = new JsonArray();
        await _host.Services.GetRequiredService<IPlaceStore>()
            .TakeOverAsync([environment == "west" ? CreatePlace("west", ("Billing", "1"), ("orders", "2")) : CreatePlace(environment, ("orders", "2"))], hasBuilds: true, TestContext.Current.CancellationToken);
        _host.Time.Now += HubReader.Lifetime + TimeSpan.FromSeconds(1);

        Assert.Equal(expected, Assert.Single(await GetAllAsync()).IsNeeded);
    }

    [Fact]
    public async Task WhatRunsIsNeededAlsoWhenTheReadingIsIncomplete()
    {
        AddBuild("Orders", "1", tags: "env:east");
        await MakeAsync(Good);

        // In use, but its upload failed
        _host.Hub.AddBuild("CONTAINER", "billing", "1", tags: ["env:west"]).Remove("lastBomImport");
        _host.Time.Now += HubReader.Lifetime + TimeSpan.FromSeconds(1);

        Assert.True(Assert.Single(await GetAllAsync()).IsNeeded);
    }

    [Fact]
    public async Task ItCanBeEndedWithoutAPage()
    {
        var old = AddBuild("Orders", "1", tags: "env:east");
        AddBuild("Billing", "1", tags: "env:west");
        await MakeAsync(Good);
        await MakeAsync(Good with { Environments = ["west"] });

        _host.Hub.Server.Projects.Clear();
        _host.Time.Now += HubReader.Lifetime + TimeSpan.FromSeconds(1);

        Assert.All(await GetAllAsync(), x => Assert.False(x.HasPage));
        Assert.Equal(HttpStatusCode.NoContent, (await _administrator.SendAsync("DELETE", $"api/exceptions/{(await GetAllAsync())[0].Id}")).Status);
    }

    [Fact]
    public async Task TwoPeopleCannotMakeTheSameOne()
    {
        AddBuild("Orders", "1", tags: "env:east");
        // Read before, so both only wait for the database
        await GetDetailAsync();

        List<Task<HttpStatusCode>> both;
        await using (await _host.Database.LockAsync("support_exceptions"))
        {
            both = [SendAsync("api/exceptions", Good), SendAsync("api/exceptions", Good)];
            await _host.Database.WaitForLocksAsync(2);
        }

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Conflict], (await Task.WhenAll(both)).Order());
        Assert.Single(await GetAllAsync());
    }

    [Fact]
    public async Task OneThatRanOutCannotBeEndedAnyMore()
    {
        AddBuild("Orders", "1", tags: "env:east");
        await MakeAsync(Good with { ReviewOn = Today });
        var id = Assert.Single(await GetAllAsync()).Id;
        // A session lasts eight hours, so this one is still open at midnight
        _host.Time.Now += TimeSpan.FromHours(7);
        var (visitor, _, _) = await _host.AddAsync(_administrator, "eddie", Role.Editor);

        _host.Time.Now = new DateTimeOffset(Today.AddDays(1), new TimeOnly(0, 1), TimeSpan.Zero);

        Assert.Equal(HttpStatusCode.NotFound, (await visitor.SendAsync("DELETE", $"api/exceptions/{id}")).Status);
        Assert.Equal(ExceptionState.Ended, Assert.Single((await visitor.GetAsync<Answer<IReadOnlyList<ExceptionInfo>>>("GET", "api/exceptions")).Content).State);
    }

    [Fact]
    public async Task OnlyEditorsAndAdministratorsMakeThem()
    {
        AddBuild("Orders", "1", tags: "env:east");
        var (viewer, _, _) = await _host.AddAsync(_administrator, "vera", Role.Viewer);
        var (editor, _, _) = await _host.AddAsync(_administrator, "eddie", Role.Editor);

        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.SendAsync("POST", "api/exceptions", Good)).Status);
        foreach (var purpose in Enum.GetValues<KeyPurpose>())
        {
            var program = _host.CreateVisitor();
            program.Key = (await _administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest($"{purpose}", purpose, Today.AddDays(30)))).Key;
            Assert.Equal(HttpStatusCode.Forbidden, (await program.SendAsync("POST", "api/exceptions", Good)).Status);
        }

        Assert.Equal(HttpStatusCode.NoContent, (await editor.SendAsync("POST", "api/exceptions", Good)).Status);
        var id = Assert.Single(await GetAllAsync()).Id;
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.SendAsync("POST", $"api/exceptions/{id}/review", new ExceptionReview("x", Today))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.SendAsync("DELETE", $"api/exceptions/{id}")).Status);
        // A reader sees the reason
        Assert.Single((await viewer.GetAsync<Answer<IReadOnlyList<ExceptionInfo>>>("GET", "api/exceptions")).Content);
    }

    [Fact]
    public async Task AnExceptionThatIsNotClearIsRefused()
    {
        var build = AddBuild("Orders", "1", tags: "env:east");
        _host.Hub.AddComponent(build, "Quill", "2.0", "pkg:nuget/Quill@2.0");
        ExceptionRequest[] wrong =
        [
            Good with { Environments = [] },
            Good with { Environments = null },
            Good with { IsEverywhere = true },
            Good with { Environments = ["east", "north"] },
            Good with { Cause = (ExceptionCause)9 },
            Good with { Responsible = " " },
            Good with { Measures = null },
            Good with { Measures = "a\0b" },
            Good with { Reference = new string('x', 201) },
            Good with { RequiredUntil = null },
            Good with { RequiredUntil = Today.AddDays(-1) },
            Good with { ReviewOn = null },
            Good with { ReviewOn = Today.AddDays(-1) },
            Good with { ReviewOn = Today.AddYears(1).AddDays(1) },
            // It is supported
            Good with { Line = "2" },
        ];

        foreach (var request in wrong)
        {
            Assert.True(await SendAsync("api/exceptions", request) == HttpStatusCode.BadRequest, request.ToString());
        }

        Assert.Equal(HttpStatusCode.NotFound, await SendAsync("api/exceptions", Good with { Product = "ink" }));
        Assert.Equal(HttpStatusCode.NotFound, await SendAsync("api/exceptions", Good with { Line = null }));
        Assert.Empty(await GetAllAsync());
    }

    [Theory]
    [InlineData(CheckMode.Off, 1, 0, null)]
    [InlineData(CheckMode.Count, 1, 0, 1)]
    [InlineData(CheckMode.On, 0, 1, null)]
    public async Task ARuleOnlyCountsWhereTheExceptionDoesNot(CheckMode mode, int openInWest, int setAsideInWest, int? wouldSetAsideInWest)
    {
        AddFinding(AddBuild("Orders", "1", tags: ["env:east", "env:west"]), "CVE-2026-1", "LOW");
        await MakeAsync(Good);
        Assert.Equal(HttpStatusCode.NoContent, (await _administrator.SendAsync("PUT", $"api/rules/{RuleKind.LowRisk}", new RuleChange(mode == CheckMode.Off ? CheckMode.Count : mode))).Status);
        if (mode == CheckMode.Off)
        {
            await _administrator.SendAsync("PUT", $"api/rules/{RuleKind.LowRisk}", new RuleChange(mode));
        }

        // The exception comes first, whatever the rule does
        var east = await GetFindingsAsync("&environment=east");
        Assert.Equal((0, 1, 0, 0), (east.Total, east.Covered, east.SetAside, east.WouldSetAside ?? 0));
        var west = await GetFindingsAsync("&environment=west");
        Assert.Equal((openInWest, 0, setAsideInWest, wouldSetAsideInWest), (west.Total, west.Covered, west.SetAside, west.WouldSetAside));
        Assert.Equal(1, (await GetFindingsAsync("")).Covered);
    }

    [Theory]
    [InlineData(CheckMode.Count)]
    [InlineData(CheckMode.On)]
    public async Task TheRuleCountsNothingInUseWhereTheExceptionCoversAllOfIt(CheckMode mode)
    {
        AddFinding(AddBuild("Orders", "1", isLatest: true, tags: "env:east"), "CVE-2026-1", "LOW");
        await MakeAsync(Good);
        await _administrator.SendAsync("PUT", $"api/rules/{RuleKind.LowRisk}", new RuleChange(mode));

        // Only the next delivery is left
        var rule = Assert.Single(await GetAsync<IReadOnlyList<RuleStatus>>("rules"));
        Assert.Equal((1, 0), (rule.Matching, rule.MatchingInUse));
    }

    private static Place CreatePlace(string name, params (string Name, string Version)[] applications) => new()
    {
        Kind = ItemKind.Environment,
        Name = name,
        IsKindKnown = true,
        Links = [.. applications.Select(x => new PlaceLink { Target = new LinkTarget(ItemKind.Application, x.Name, x.Version), DataFrom = null, RenewedAt = default, RenewedBy = "", EndsAt = default })],
    };

    private JsonObject AddBuild(string name, string version, bool isLatest = false, params string[] tags)
    {
        var build = _host.Hub.AddBuild("APPLICATION", name, version, latest: isLatest, tags: tags);
        _host.Hub.AddComponent(build, "Quill", "1.0", "pkg:nuget/Quill@1.0");
        return build;
    }

    private void AddFinding(JsonObject build, string number, string severity = "HIGH", bool isExploited = false, double? likelihood = 0.001) =>
        _host.Hub.AddFinding(build, _host.Hub.AddComponent(build, "Quill", "1.0", "pkg:nuget/Quill@1.0"), number, severity, isExploited: isExploited, likelihood: likelihood);

    private async Task<T> GetAsync<T>(string address) => (await _administrator.GetAsync<Answer<T>>("GET", $"api/{address}")).Content;

    private Task<FindingList> GetFindingsAsync(string filter) => GetAsync<FindingList>($"vulnerabilities?take=100{filter}");

    private async Task MakeAsync(ExceptionRequest request)
    {
        var (status, body) = await _administrator.SendAsync("POST", "api/exceptions", request);
        Assert.True(status == HttpStatusCode.NoContent, $"{status} {body}");
    }

    private async Task<HttpStatusCode> SendAsync(string address, object request) => (await _administrator.SendAsync("POST", address, request)).Status;

    private async Task<SupportList> GetListAsync(string filter, Visitor? visitor = null) => (await (visitor ?? _administrator).GetAsync<Answer<SupportList>>("GET", $"api/support?take=100{filter}")).Content;

    private async Task<SupportDetail> GetDetailAsync() => (await _administrator.GetAsync<Answer<SupportDetail>>("GET", "api/support-line?product=quill&line=1")).Content;

    private async Task<IReadOnlyList<ExceptionInfo>> GetAllAsync() => (await _administrator.GetAsync<Answer<IReadOnlyList<ExceptionInfo>>>("GET", "api/exceptions")).Content;
}
