using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Hub.Decisions;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>What the rule sets aside, and above all what it does not.</summary>
public sealed class RuleTests : IAsyncLifetime
{
    private const string Number = "CVE-2026-1";
    private const string Quill = "pkg:nuget/Quill@1.0";

    private SignInHost _host = null!;
    private Visitor _administrator = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await SignInHost.StartAsync();
        (_administrator, _) = await _host.SignInFirstAsync();
    }

    // Null when there is no database, and the test was skipped
    public async ValueTask DisposeAsync() => await (_host?.DisposeAsync() ?? ValueTask.CompletedTask);

    [Fact]
    public async Task ItIsOffUntilSomebodyTurnsItOn()
    {
        AddFinding(AddBuild());

        Assert.Equal((1, 0), await CountAsync());
        Assert.Equal(new RuleStatus(RuleKind.LowRisk, CheckMode.Off, null, null, null, null), await GetRuleAsync());
    }

    [Fact]
    public async Task WhatItSetsAsideIsStillThere()
    {
        var build = AddBuild();
        AddFinding(build);
        AddFinding(build, "CVE-2026-2", "HIGH");
        await SetAsync(CheckMode.On);

        Assert.Equal((1, 1), await CountAsync());

        Assert.Equal(Number, Assert.Single((await GetListAsync("&setAside=true")).Items).Vulnerability);
        var overview = await GetAsync<Overview>("overview");
        Assert.Equal((1, 1), (overview.FindingsInUse, overview.SetAsideInUse));
        var detail = await GetFindingAsync();
        Assert.Equal((true, true), (detail.Summary.MatchesRule, Assert.Single(detail.Builds).IsSetAside));
        var page = await GetAsync<BuildDetail>($"builds/{FakeHub.GetId(build)}");
        var component = Assert.Single(page.Components);
        Assert.Equal((CheckResult.Found, 1, 1), (component.Result, component.SetAside.Count, page.OpenFindings));
        var version = Assert.Single(Assert.Single((await GetAsync<SearchResult>("search?q=quill")).Components).Versions);
        Assert.Contains(Number, version.Vulnerabilities!);
        var rule = await GetRuleAsync();
        Assert.Equal((CheckMode.On, 1, 1, "admin"), (rule.Mode, rule.Matching, rule.MatchingInUse, rule.ChangedBy));
    }

    [Fact]
    public async Task WhileItOnlyCountsEverythingStaysOpen()
    {
        var build = AddBuild();
        AddFinding(build);
        AddFinding(build, "CVE-2026-2", "HIGH");
        await SetAsync(CheckMode.Count);

        var list = await GetListAsync("");
        Assert.Equal((2, 1, true), (list.Total, list.SetAside, list.IsRuleOnlyCounting));
        Assert.Equal(1, (await GetListAsync("&setAside=true")).Total);
        Assert.Equal((2, 0), ((await GetAsync<Overview>("overview")).FindingsInUse, (await GetAsync<Overview>("overview")).SetAsideInUse));
        Assert.Equal((true, false), ((await GetFindingAsync()).Summary.MatchesRule, Assert.Single((await GetFindingAsync()).Builds).IsSetAside));
        Assert.Equal((CheckMode.Count, 1), ((await GetRuleAsync()).Mode, (await GetRuleAsync()).Matching));
    }

    [Theory]
    [InlineData("LOW", 0.001, false, 1)]
    [InlineData("MEDIUM", 0.0099, false, 1)]
    [InlineData("MEDIUM", 0.01, false, 0)]
    [InlineData("HIGH", 0.001, false, 0)]
    [InlineData("INFO", 0.001, false, 0)]
    [InlineData("LOW", 0.001, true, 0)]
    // A value that is missing never counts as low
    [InlineData("UNASSIGNED", 0.001, false, 0)]
    [InlineData("LOW", null, false, 0)]
    [InlineData("LOW", 0.001, null, 0)]
    public async Task OnlyWhatIsKnownToBeOfLowRiskIsSetAside(string severity, double? likelihood, bool? isExploited, int expected)
    {
        var finding = AddFinding(AddBuild(), severity: severity, likelihood: likelihood);
        finding["vulnerability"]!["isKev"] = isExploited;
        if (isExploited == null)
        {
            finding["vulnerability"]!.AsObject().Remove("isKev");
            _host.Hub.KnowsExploited = false;
        }

        await SetAsync(CheckMode.On);

        Assert.Equal((1 - expected, expected), await CountAsync());
        Assert.Equal((severity == "LOW") && (likelihood == null || isExploited == null) ? 1 : 0, (await GetRuleAsync()).MissingValues);
    }

    [Theory]
    [InlineData("HIGH", 0.001, false)]
    [InlineData("LOW", 0.02, false)]
    [InlineData("LOW", 0.001, true)]
    public async Task EverySourceHasToAgreeAlsoUnderAnotherNumber(string severity, double likelihood, bool isExploited)
    {
        const string Advisory = "GHSA-aaaa-bbbb-cccc";
        var build = AddBuild();
        AddFinding(build);
        _host.Hub.AddFinding(build, _host.Hub.AddComponent(build, "Ink", "1.0", "pkg:nuget/Ink@1.0"), Advisory, severity, source: "GITHUB",
            alias: new JsonObject { ["cveId"] = Number, ["ghsaId"] = Advisory }, isExploited: isExploited, likelihood: likelihood);
        await SetAsync(CheckMode.On);

        Assert.Equal((2, 0), await CountAsync());
    }

    [Theory]
    [InlineData(CheckMode.On)]
    [InlineData(CheckMode.Count)]
    public async Task NothingIsSetAsideWhileASourceIsSilent(CheckMode mode)
    {
        await _host.DisposeAsync();
        _host = await SignInHost.StartAsync();
        // The second one has no address that answers, and never did
        await _host.RestartAsync("--plugins", $"{_host.PluginAddress},http://127.0.0.1:1");
        (_administrator, _) = await _host.SignInFirstAsync();
        AddFinding(AddBuild());
        await SetAsync(mode);

        Assert.Equal((1, 0), await CountAsync());

        var rule = await GetRuleAsync();
        Assert.Equal((null, null, 1), (rule.Matching, rule.MatchingInUse, rule.MissingValues));
    }

    [Fact]
    public async Task AnAdvisoryForSeveralNumbersKeepsEachOfThemOpen()
    {
        const string Advisory = "GHSA-aaaa-bbbb-cccc";
        var build = AddBuild();
        // One of them has a reason of its own. That does not explain the advisory for the other one
        AddFinding(build, severity: "HIGH");
        AddFinding(build, "CVE-2026-2");
        await SetAsync(CheckMode.On);
        Assert.Equal((1, 1), await CountAsync());

        var ink = _host.Hub.AddComponent(build, "Ink", "1.0", "pkg:nuget/Ink@1.0");
        var advisory = _host.Hub.AddFinding(build, ink, Advisory, "HIGH", source: "GITHUB", alias: new JsonObject { ["cveId"] = Number, ["ghsaId"] = Advisory }, likelihood: 0.001);
        advisory["vulnerability"]!["aliases"]!.AsArray().Add((JsonNode)new JsonObject { ["cveId"] = "CVE-2026-2", ["ghsaId"] = Advisory });
        ReadAgain();

        Assert.Equal(0, (await CountAsync()).SetAside);
    }

    [Theory]
    [InlineData("LOW", null, true)]
    [InlineData("LOW", 0.02, null)]
    [InlineData("HIGH", null, null)]
    public async Task WhatIsOpenForAnotherReasonIsNotCountedAsMissing(string severity, double? likelihood, bool? isExploited)
    {
        _host.Hub.KnowsExploited = isExploited != null;
        var finding = AddFinding(AddBuild(), severity: severity, likelihood: likelihood);
        finding["vulnerability"]!["isKev"] = isExploited;
        await SetAsync(CheckMode.On);

        Assert.Equal(1, (await CountAsync()).Open);
        Assert.Equal(0, (await GetRuleAsync()).MissingValues);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhatAttackersUsedIsRememberedWithoutADecision(bool isSeenByTheWatch)
    {
        var finding = AddFinding(AddBuild());
        await SetAsync(CheckMode.On);
        finding["vulnerability"]!["isKev"] = true;
        ReadAgain();
        if (isSeenByTheWatch)
        {
            await _host.Services.GetRequiredService<AttackWatch>().RunOnceAsync(TestContext.Current.CancellationToken);
        }
        else
        {
            Assert.Equal((1, 0), await CountAsync());
        }

        finding["vulnerability"]!["isKev"] = false;
        ReadAgain();

        Assert.Equal((1, 0), await CountAsync());
        Assert.Equal(0, (await GetRuleAsync()).MissingValues);
    }

    [Fact]
    public async Task WhatAttackersUsedIsRememberedForEveryProduct()
    {
        var finding = AddFinding(AddBuild());
        await SetAsync(CheckMode.On);
        finding["vulnerability"]!["isKev"] = true;
        ReadAgain();
        Assert.Equal((1, 0), await CountAsync());

        _host.Hub.Findings.Clear();
        AddFinding(_host.Hub.AddBuild("APPLICATION", "Billing", "1", tags: "env:test"));
        ReadAgain();

        Assert.Equal((1, 0), await CountAsync());
        var detail = await GetFindingAsync();
        // Nobody decided, so an exception could still cover it
        Assert.Equal((false, true), (detail.IsKeptOpen, detail.IsKeptFromRule));
    }

    [Fact]
    public async Task ADecisionFromBeforeTheTableRemembersItForEveryProductToo()
    {
        var orders = AddBuild();
        var finding = AddFinding(orders);
        await DecideAsync(DecisionKind.RiskAccepted, orders);
        await SetAsync(CheckMode.On);
        finding["vulnerability"]!["isKev"] = true;
        ReadAgain();
        Assert.Equal((1, 0), await CountAsync());
        await ExecuteAsync("DELETE FROM attacks");

        _host.Hub.Findings.Clear();
        AddFinding(_host.Hub.AddBuild("APPLICATION", "Billing", "1", tags: "env:test"));
        ReadAgain();

        Assert.Equal((1, 0), await CountAsync());
    }

    [Theory]
    [InlineData(Number, "GHSA-aaaa-bbbb-cccc")]
    [InlineData("GHSA-aaaa-bbbb-cccc", Number)]
    public async Task WhatAttackersUsedIsRememberedUnderALinkedNumber(string attacked, string other)
    {
        var build = AddBuild();
        var finding = AddFinding(build, attacked);
        await SetAsync(CheckMode.On);
        finding["vulnerability"]!["isKev"] = true;
        ReadAgain();
        Assert.Equal((1, 0), await CountAsync());

        // Only a third record knows that both are the same
        finding["vulnerability"]!["isKev"] = false;
        AddFinding(build, other);
        _host.Hub.AddFinding(build, _host.Hub.AddComponent(build, "Ink", "1.0", "pkg:nuget/Ink@1.0"), "GHSA-aaaa-bbbb-cccc", "LOW", source: "GITHUB",
            alias: new JsonObject { ["cveId"] = Number, ["ghsaId"] = "GHSA-aaaa-bbbb-cccc" }, likelihood: 0.001);
        ReadAgain();

        Assert.Equal(0, (await CountAsync()).SetAside);
        Assert.True((await GetFindingAsync(other)).IsKeptFromRule);
    }

    [Fact]
    public async Task ANumberThatCannotBeKeptDoesNotStopTheOthers()
    {
        var build = AddBuild();
        var finding = AddFinding(build);
        AddFinding(build, new string('x', 300))["vulnerability"]!["isKev"] = true;
        await SetAsync(CheckMode.On);

        foreach (var isExploited in new[] { true, false })
        {
            finding["vulnerability"]!["isKev"] = isExploited;
            ReadAgain();
            Assert.Equal((2, 0), await CountAsync());
        }

        Assert.Contains(_host.Lines, x => x.Contains("1 vulnerabilities that attackers use have a number that cannot be kept", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ADecisionRemembersAnAttackAlsoWhenTheTableCannotKeepIt()
    {
        var finding = AddFinding(AddBuild());
        await DecideAsync(DecisionKind.RiskAccepted);
        await ExecuteAsync("ALTER TABLE attacks ADD CONSTRAINT full_disk CHECK (\"Number\" = '')");

        foreach (var isExploited in new[] { true, false })
        {
            finding["vulnerability"]!["isKev"] = isExploited;
            ReadAgain();
            Assert.Equal((1, 0), await CountAsync());
        }

        Assert.Contains(_host.Lines, x => x.Contains("It is tried again", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ABuildThatASourceDidNotLookAtStaysOpen()
    {
        await using var scanner = new InventedPlugin();
        await scanner.StartAsync();
        await _host.DisposeAsync();
        _host = await SignInHost.StartAsync();
        await _host.RestartAsync("--plugins", $"{_host.PluginAddress},{scanner.Address}");
        (_administrator, _) = await _host.SignInFirstAsync();
        var (orders, billing) = (AddBuild(), _host.Hub.AddBuild("APPLICATION", "Billing", "1", tags: "env:test"));
        AddFinding(orders);
        AddFinding(billing);
        scanner.AddBuild(FakeHub.GetId(orders));
        scanner.AddBuild(FakeHub.GetId(billing), isChecked: false);
        await SetAsync(CheckMode.On);

        // The same vulnerability is in both lists, each with its own build
        Assert.Equal((1, 1), await CountAsync());
        Assert.Equal("Billing", Assert.Single(Assert.Single((await GetListAsync("")).Items).Products).Name);
        Assert.Equal(1, (await GetRuleAsync()).MissingValues);
    }

    [Fact]
    public async Task ItIsOpenAgainWhenItBecomesLikelier()
    {
        var finding = AddFinding(AddBuild());
        await SetAsync(CheckMode.On);
        Assert.Equal((0, 1), await CountAsync());

        finding["vulnerability"]!["epssScore"] = 0.02;
        ReadAgain();

        Assert.Equal((1, 0), await CountAsync());
    }

    [Fact]
    public async Task ADecisionOfAPersonComesFirst()
    {
        AddFinding(AddBuild());
        await SetAsync(CheckMode.On);

        await DecideAsync(DecisionKind.NotAffected);

        var list = await GetListAsync("");
        Assert.Equal((0, 1, 0), (list.Total, list.Decided, list.SetAside));
    }

    [Fact]
    public async Task WhatAttackersUsedIsNotSetAsideWhenTheSourceForgetsIt()
    {
        var finding = AddFinding(AddBuild());
        await DecideAsync(DecisionKind.RiskAccepted);
        await SetAsync(CheckMode.On);

        foreach (var isExploited in new[] { true, false })
        {
            finding["vulnerability"]!["isKev"] = isExploited;
            ReadAgain();
            Assert.Equal((1, 0), await CountAsync());
        }

        Assert.False((await GetFindingAsync()).Summary.MatchesRule);
    }

    [Fact]
    public async Task OnlyEditorsAndAdministratorsChangeItAndTheAuditLogSaysWho()
    {
        var (viewer, _, _) = await _host.AddAsync(_administrator, "vera", Role.Viewer);
        var (editor, _, _) = await _host.AddAsync(_administrator, "eddie", Role.Editor);
        var program = _host.CreateVisitor();
        program.Key = (await _administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest("read", KeyPurpose.Read, new DateOnly(2026, 1, 30)))).Key;

        Assert.Equal(HttpStatusCode.Forbidden, await ChangeAsync(viewer, CheckMode.On));
        Assert.Equal(HttpStatusCode.Forbidden, await ChangeAsync(program, CheckMode.On));
        Assert.Equal(HttpStatusCode.Unauthorized, await ChangeAsync(_host.CreateVisitor(), CheckMode.On));
        Assert.Equal(CheckMode.Off, (await GetRuleAsync()).Mode);
        Assert.Equal(HttpStatusCode.NoContent, await ChangeAsync(editor, CheckMode.Count));
        // Without a mode, nobody knows what was meant
        Assert.Equal(HttpStatusCode.BadRequest, (await editor.SendAsync("PUT", $"api/rules/{RuleKind.LowRisk}", new RuleChange(null))).Status);
        // The same again is no change
        Assert.Equal(HttpStatusCode.NoContent, await ChangeAsync(_administrator, CheckMode.Count));
        Assert.Equal(HttpStatusCode.NoContent, await ChangeAsync(editor, CheckMode.Off));
        Assert.Equal(HttpStatusCode.BadRequest, (await editor.SendAsync("PUT", "api/rules/7", new RuleChange(CheckMode.On))).Status);

        var entries = (await _administrator.GetAsync<AuditPage>("GET", "api/audit")).Lines.Where(x => x.Subject == "Low risk");
        Assert.Equal([("eddie", "Turned off a rule"), ("eddie", "Set a rule to only count")], entries.Select(x => (x.Actor, x.Action)));
        Assert.Equal("eddie", (await GetRuleAsync()).ChangedBy);
    }

    private JsonObject AddBuild() => _host.Hub.AddBuild("APPLICATION", "Orders", "1", tags: "env:test");

    private JsonObject AddFinding(JsonObject build, string number = Number, string severity = "LOW", double? likelihood = 0.001)
    {
        var component = _host.Hub.Server.Components[FakeHub.GetId(build)].FirstOrDefault() ?? _host.Hub.AddComponent(build, "Quill", "1.0", Quill);
        return _host.Hub.AddFinding(build, component, number, severity, likelihood: likelihood);
    }

    private void ReadAgain() => _host.Time.Now += HubReader.Lifetime + TimeSpan.FromSeconds(1);

    private async Task SetAsync(CheckMode mode) => Assert.Equal(HttpStatusCode.NoContent, await ChangeAsync(_administrator, mode));

    private static async Task<HttpStatusCode> ChangeAsync(Visitor visitor, CheckMode mode) => (await visitor.SendAsync("PUT", $"api/rules/{RuleKind.LowRisk}", new RuleChange(mode))).Status;

    private Task ExecuteAsync(string statement) => _host.UseAsync(x => x.GetRequiredService<VardhallDbContext>().Database.ExecuteSqlRawAsync(statement, TestContext.Current.CancellationToken));

    private async Task DecideAsync(DecisionKind kind, JsonObject? build = null) =>
        Assert.Equal(HttpStatusCode.NoContent, (await _administrator.SendAsync("POST", "api/decisions", new DecisionRequest(Number, Quill, kind, build == null ? DecisionScope.Everywhere : DecisionScope.Build, build == null ? null : FakeHub.GetId(build), "x", new DateOnly(2026, 1, 30)))).Status);

    private async Task<T> GetAsync<T>(string address) => (await _administrator.GetAsync<Answer<T>>("GET", $"api/{address}")).Content;

    private Task<FindingList> GetListAsync(string filter) => GetAsync<FindingList>($"vulnerabilities?take=100{filter}");

    private async Task<(int Open, int SetAside)> CountAsync()
    {
        var list = await GetListAsync("");
        return (list.Total, list.SetAside);
    }

    private Task<FindingDetail> GetFindingAsync(string number = Number) => GetAsync<FindingDetail>($"vulnerability?vulnerability={number}&component={Uri.EscapeDataString(Quill)}");

    private async Task<RuleStatus> GetRuleAsync() => Assert.Single(await GetAsync<IReadOnlyList<RuleStatus>>("rules"));
}
