using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Hub.Decisions;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Rules;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>The rules that people write. They only count.</summary>
public sealed class OwnRuleTests : IAsyncLifetime
{
    private const string Number = "CVE-2026-1";
    private const string Kernel = "pkg:deb/ubuntu/linux-libc-dev@6.8";

    private static readonly RuleScope _kernel = new() { Effect = RuleEffect.SetAside, HighestSeverity = Severity.Medium, ComponentNames = ["linux-*"], IsEverywhere = true };
    private static readonly RuleScope _urgent = new() { Effect = RuleEffect.Urgent, ComponentNames = ["linux-*"], IsEverywhere = true };

    private SignInHost _host = null!;
    private Visitor _administrator = null!;
    private AuthenticatorApp _app = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await SignInHost.StartAsync();
        (_administrator, _app) = await _host.SignInFirstAsync();
    }

    // Null when there is no database, and the test was skipped
    public async ValueTask DisposeAsync() => await (_host?.DisposeAsync() ?? ValueTask.CompletedTask);

    [Fact]
    public async Task ItCountsAndChangesNothing()
    {
        var build = AddBuild();
        AddFinding(build);
        AddFinding(build, "CVE-2026-2", "HIGH");
        AddFinding(build, "CVE-2026-3", likelihood: null);
        AddFinding(_host.Hub.AddBuild("APPLICATION", "Orders", "2"), "CVE-2026-4");

        var preview = await PreviewAsync(_kernel);
        await CreateAsync(_kernel, "Kernel headers");
        await CreateAsync(_urgent, "Passwords");

        var rules = await GetRulesAsync();
        Assert.Equal(["Kernel headers", "Passwords"], rules.Select(x => x.Name));
        Assert.Equal((2, 1, 1), (rules[0].Counts!.Matching, rules[0].Counts!.MatchingInUse, rules[0].Counts!.MissingValues));
        Assert.Equivalent(preview, rules[0].Counts, strict: true);
        Assert.Equal(new RuleExample(Number, Kernel), rules[0].Counts!.Examples[0]);
        Assert.Equal((4, 3, 0), (rules[1].Counts!.Matching, rules[1].Counts!.MatchingInUse, rules[1].Counts!.MissingValues));
        Assert.Equal(("admin", _host.Time.Now), (rules[0].ChangedBy, rules[0].ChangedAt));

        var list = await GetAsync<FindingList>("vulnerabilities?take=100");
        Assert.Equal((4, 0, 0), (list.Total, list.SetAside, list.Urgent));
        Assert.All(list.Items, x => Assert.Equal((false, false), (x.IsUrgent, x.MatchesRule)));
    }

    [Fact]
    public async Task ItCountsWhatTheRuleForLowRiskSetsAsideToo()
    {
        AddFinding(AddBuild());
        await CreateAsync(_kernel);
        await CreateAsync(_urgent);
        Assert.Equal(HttpStatusCode.NoContent, (await _administrator.SendAsync("PUT", $"api/rules/{RuleKind.LowRisk}", new RuleChange(CheckMode.On))).Status);

        Assert.Equal(1, (await GetAsync<FindingList>("vulnerabilities")).SetAside);
        Assert.All(await GetRulesAsync(), x => Assert.Equal(1, x.Counts!.Matching));
    }

    [Fact]
    public async Task ADecisionComesFirst()
    {
        AddFinding(AddBuild());
        await CreateAsync(_kernel);
        await CreateAsync(_urgent);
        var decision = new DecisionRequest(Number, Kernel, DecisionKind.NotAffected, DecisionScope.Everywhere, null, "x", null);
        Assert.Equal(HttpStatusCode.NoContent, (await _administrator.SendAsync("POST", "api/decisions", decision)).Status);

        Assert.All(await GetRulesAsync(), x => Assert.Equal((0, 0), (x.Counts!.Matching, x.Counts!.MissingValues)));
    }

    [Fact]
    public async Task ItCountsOnlyItsProducts()
    {
        AddFinding(AddBuild());
        AddFinding(_host.Hub.AddBuild("CONTAINER", "registry.example/shop", "1"));
        AddFinding(_host.Hub.AddBuild("CONTAINER", "other.example/shop", "1"));

        Assert.Equal((1, 0), await CountAsync(BuildKind.Container, "registry.example/shop"));
        Assert.Equal((1, 1), await CountAsync(BuildKind.Application, "orders"));
        // It does not exist any more
        Assert.Equal((0, 0), await CountAsync(BuildKind.Application, "Gone"));

        async Task<(int?, int?)> CountAsync(BuildKind kind, string name)
        {
            var counts = await PreviewAsync(_kernel with { IsEverywhere = false, Products = [new() { Kind = kind, Name = name }] });
            return (counts.Matching, counts.MatchingInUse);
        }
    }

    [Fact]
    public async Task ASourceThatNeverAnsweredIsNotZero()
    {
        await _host.DisposeAsync();
        _host = await SignInHost.StartAsync();
        // The second one has no address that answers, and never did
        await _host.RestartAsync("--plugins", $"{_host.PluginAddress},http://127.0.0.1:1");
        (_administrator, _app) = await _host.SignInFirstAsync();
        AddFinding(AddBuild());
        await CreateAsync(_kernel);
        await CreateAsync(_urgent);

        Assert.All(await GetRulesAsync(), x => Assert.Equal((null, null), (x.Counts!.Matching, x.Counts!.MatchingInUse)));
        Assert.Null((await PreviewAsync(_kernel)).Matching);
    }

    [Fact]
    public async Task ASourceThatIsSilentForTooLongIsNotZero()
    {
        AddFinding(AddBuild());
        await CreateAsync(_kernel);
        Assert.Equal(1, Assert.Single(await GetRulesAsync()).Counts!.Matching);

        await _host.StopPluginAsync();
        await GoToAsync(_host.Time.Now + RuleLimits.MaximumAge + HubReader.Lifetime);
        await _administrator.GetAsync<Answer<IReadOnlyList<PluginStatus>>>("GET", "api/plugins");

        var rule = Assert.Single(await GetRulesAsync());
        Assert.Equal((null, null), (rule.Counts!.Matching, rule.Counts!.MatchingInUse));
        Assert.Null((await PreviewAsync(_kernel)).Matching);
    }

    [Fact]
    public async Task ItMatchesNothingFromTheDayAfterItsLastOne()
    {
        AddFinding(AddBuild());
        var today = DateOnly.FromDateTime(_host.Time.Now.UtcDateTime);
        await CreateAsync(_kernel with { LastDay = today });

        await GoToAsync(new DateTimeOffset(today, new TimeOnly(23, 59), TimeSpan.Zero));
        Assert.Equal((false, 1), (Assert.Single(await GetRulesAsync()).HasEnded, Assert.Single(await GetRulesAsync()).Counts!.Matching));

        await GoToAsync(new DateTimeOffset(today.AddDays(1), TimeOnly.MinValue, TimeSpan.Zero));
        var rule = Assert.Single(await GetRulesAsync());
        Assert.True(rule.HasEnded);
        Assert.Null(rule.Counts);
        // Zero would say that it matches nothing by chance
        Assert.Equal(HttpStatusCode.BadRequest, (await _administrator.SendAsync("POST", "api/rules/own/preview", rule.Scope)).Status);
    }

    /// <summary>Nobody opens a page while the source says it.</summary>
    [Fact]
    public async Task WhatAttackersUsedOnceIsNotCountedToSetAside()
    {
        var finding = AddFinding(AddBuild());
        await CreateAsync(_kernel);
        finding["vulnerability"]!["isKev"] = true;
        ReadAgain();
        await _host.UseAsync(x => x.GetRequiredService<DecisionReader>().KeepAttacksAsync(TestContext.Current.CancellationToken));
        finding["vulnerability"]!["isKev"] = false;
        ReadAgain();

        var counts = Assert.Single(await GetRulesAsync()).Counts!;
        Assert.Equal((0, 0), (counts.Matching, counts.MissingValues));
        Assert.Equal(1, (await PreviewAsync(_urgent)).Matching);
    }

    [Fact]
    public async Task EveryChangeIsRecordedCompletely()
    {
        var name = new string('n', 200);
        var reason = string.Concat(Enumerable.Repeat("è\n", 999)) + "ab";
        var scope = _kernel with { ComponentNames = [.. Enumerable.Range(100, 50).Select(x => new string('a', 197) + x)] };
        await CreateAsync(scope, name, reason);
        var rule = Assert.Single(await GetRulesAsync());
        Assert.Equal(reason, rule.Reason);
        Assert.Equal(HttpStatusCode.NoContent, await ChangeAsync(_administrator, rule, scope with { LikelihoodBelowPercent = 0.5 }, "Short"));
        Assert.Equal(HttpStatusCode.NoContent, await DeleteAsync(_administrator, Assert.Single(await GetRulesAsync())));

        Assert.Empty(await GetRulesAsync());
        var lines = await GetLogAsync();
        Assert.Equal(["Deleted a rule", "Changed a rule", "Created a rule"], lines.Select(x => x.Action));
        Assert.Equal([false, false, true], lines.Select(x => x.Before == null));
        Assert.Equal([true, false, false], lines.Select(x => x.After == null));
        Assert.Equal((lines[2].After, lines[1].After), (lines[1].Before, lines[0].Before));
        var before = JsonNode.Parse(lines[1].Before!)!;
        Assert.Equal((name, reason, "Count"), ((string?)before["name"], (string?)before["reason"], (string?)before["mode"]));
        Assert.Equal(scope.ComponentNames, before["rule"]!["componentNames"]!.AsArray().Select(x => (string?)x));
        Assert.Equal(0.5, (double?)JsonNode.Parse(lines[1].After!)!["rule"]!["likelihoodBelowPercent"]);
    }

    [Fact]
    public async Task AChangeThatCannotBeRecordedIsNotMade()
    {
        await CreateAsync(_kernel);
        var rule = Assert.Single(await GetRulesAsync());
        await ExecuteAsync("""ALTER TABLE audit_entries ADD CONSTRAINT nothing CHECK ("Action" NOT LIKE '%a rule') NOT VALID""");

        Assert.NotEqual(HttpStatusCode.NoContent, (await _administrator.SendAsync("POST", "api/rules/own", CreateRequest(_urgent))).Status);
        Assert.NotEqual(HttpStatusCode.NoContent, await ChangeAsync(_administrator, rule, _kernel, "Other"));
        Assert.NotEqual(HttpStatusCode.NoContent, await DeleteAsync(_administrator, rule));

        Assert.Equivalent(rule, Assert.Single(await GetRulesAsync()), strict: true);
    }

    [Fact]
    public async Task NobodyChangesWhatSomebodyElseChangedSinceThen()
    {
        var (editor, _, _) = await _host.AddAsync(_administrator, "eddie", Role.Editor);
        await CreateAsync(_kernel);
        var seen = Assert.Single(await GetRulesAsync());
        Assert.Equal(HttpStatusCode.NoContent, await ChangeAsync(editor, seen, _kernel with { ComponentNames = ["linux-libc-*"] }));

        Assert.Equal(HttpStatusCode.Conflict, await ChangeAsync(_administrator, seen, _kernel));
        Assert.Equal(HttpStatusCode.Conflict, await DeleteAsync(_administrator, seen));
        Assert.Equal(HttpStatusCode.Conflict, (await _administrator.SendAsync("DELETE", $"api/rules/own/{seen.Id}")).Status);

        var rule = Assert.Single(await GetRulesAsync());
        Assert.Equal(("linux-libc-*", "eddie"), (Assert.Single(rule.Scope!.ComponentNames!), rule.ChangedBy));
        Assert.Equal(HttpStatusCode.BadRequest, await ChangeAsync(_administrator, rule, _urgent));
        Assert.Equal(HttpStatusCode.NoContent, await DeleteAsync(_administrator, rule));
        Assert.Equal(HttpStatusCode.NotFound, await DeleteAsync(_administrator, rule));
        Assert.Equal(HttpStatusCode.NotFound, await ChangeAsync(_administrator, rule, _kernel));
    }

    [Theory]
    [InlineData("""{"effect":"SetAside","highestSeverity":"Medium","componentNames":["linux-*"],"isEverywhere":true,"environments":["test"]}""")]
    [InlineData("""{"effect":"SetAside","highestSeverity":2,"componentNames":["linux-*"],"isEverywhere":true}""")]
    [InlineData("""{"effect":"SetAside","highestSeverity":"Medium","componentNames":["*"],"isEverywhere":true}""")]
    [InlineData("[]")]
    public async Task AStoredRuleThatIsNotKnownCompletelyMatchesNothing(string scope)
    {
        AddFinding(AddBuild());
        await CreateAsync(_kernel);
        await _host.UseAsync(x => x.GetRequiredService<VardhallDbContext>().Database.ExecuteSqlAsync($"""UPDATE own_rules SET "Scope" = {scope}::jsonb""", TestContext.Current.CancellationToken));

        var rule = Assert.Single(await GetRulesAsync());

        Assert.Null(rule.Scope);
        Assert.Null(rule.Counts);
        Assert.Equal(HttpStatusCode.Conflict, await ChangeAsync(_administrator, rule, _kernel));
        // It is not on, so the others go on
        Assert.Equal(1, (await PreviewAsync(_kernel)).Matching);
        Assert.Equal(HttpStatusCode.NoContent, await DeleteAsync(_administrator, rule));
        Assert.Contains("rule", (await GetLogAsync())[0].Before, StringComparison.Ordinal);
    }

    /// <summary>Somebody went back from a version that turns rules on. It could say that something is urgent.</summary>
    [Theory]
    [InlineData("On")]
    [InlineData("Sometimes")]
    public async Task ARuleThatIsOnStopsEveryOther(string mode)
    {
        AddFinding(AddBuild());
        var (editor, _, _) = await _host.AddAsync(_administrator, "eddie", Role.Editor);
        Assert.Equal(HttpStatusCode.NoContent, (await _administrator.SendAsync("PUT", $"api/rules/{RuleKind.LowRisk}", new RuleChange(CheckMode.On))).Status);
        await CreateAsync(_urgent, "Passwords");
        Assert.Equal(1, (await GetAsync<FindingList>("vulnerabilities")).SetAside);

        await ExecuteAsync($"""UPDATE own_rules SET "Mode" = '{mode}'""");

        var list = await _administrator.GetAsync<Answer<FindingList>>("GET", "api/vulnerabilities");
        Assert.Equal((1, 0), (list.Content.Total, list.Content.SetAside));
        Assert.Contains(list.Problems, x => x.Contains("\"Passwords\"", StringComparison.Ordinal));
        Assert.Null(Assert.Single(await GetAsync<IReadOnlyList<RuleStatus>>("rules")).Matching);
        Assert.Null((await PreviewAsync(_kernel)).Matching);
        var rule = Assert.Single(await GetRulesAsync());
        Assert.Equal((true, null, null), (rule.IsOn, rule.Scope, rule.Counts));
        Assert.Equal(HttpStatusCode.Forbidden, await DeleteAsync(editor, rule));
        Assert.Equal(HttpStatusCode.Conflict, await ChangeAsync(_administrator, rule, _urgent));

        Assert.Equal(HttpStatusCode.NoContent, await DeleteAsync(_administrator, rule));
        Assert.Equal(1, (await GetAsync<FindingList>("vulnerabilities")).SetAside);
    }

    [Theory]
    [InlineData("""{"name":"x","reason":"x","mode":"On","scope":$}""")]
    [InlineData("""{"name":"x","name":"y","reason":"x","scope":$}""")]
    [InlineData("""{"name":"x","scope":$}""")]
    [InlineData("""{"name":"x","reason":" ","scope":$}""")]
    [InlineData("""{"name":"x","reason":null,"scope":$}""")]
    [InlineData("""{"name":"x","reason":"x","scope":null}""")]
    [InlineData("""{"name":"x","reason":"x","scope":{"effect":"SetAside","highestSeverity":"Medium","isEverywhere":true}}""")]
    [InlineData("""{"name":"x","reason":"x","scope":{"effect":"SetAside","highestSeverity":"Medium","componentNames":["linux-*"],"isEverywhere":true,"lastDay":"2020-01-01"}}""")]
    [InlineData("null")]
    [InlineData("")]
    public async Task ARequestThatIsNotUnderstoodStoresNothing(string body)
    {
        using var content = new StringContent(body.Replace("$", RuleJson.Write(_kernel), StringComparison.Ordinal), Encoding.UTF8, "application/json");

        Assert.Equal(HttpStatusCode.BadRequest, (await _administrator.SendAsync("POST", "api/rules/own", content)).Status);
        Assert.Empty(await GetRulesAsync());
    }

    [Fact]
    public async Task ThereIsAMaximumOfRules()
    {
        await ExecuteAsync($$"""INSERT INTO own_rules ("Id", "Name", "Reason", "Mode", "Scope", "ChangedBy", "ChangedAt") SELECT gen_random_uuid(), 'x', 'x', 'Count', '{{RuleJson.Write(_kernel).Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal)}}', 'x', now() FROM generate_series(1, 199)""");
        await CreateAsync(_kernel);

        Assert.Equal(HttpStatusCode.BadRequest, (await _administrator.SendAsync("POST", "api/rules/own", CreateRequest(_kernel))).Status);
        Assert.Equal(200, (await GetRulesAsync()).Count);
    }

    [Fact]
    public async Task AViewerSeesTheRulesAndChangesNone()
    {
        var (viewer, _, _) = await _host.AddAsync(_administrator, "vera", Role.Viewer);
        await CreateAsync(_kernel);
        var rule = Assert.Single((await viewer.GetAsync<Answer<IReadOnlyList<OwnRuleInfo>>>("GET", "api/rules/own")).Content);

        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.SendAsync("POST", "api/rules/own", CreateRequest(_kernel))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.SendAsync("POST", "api/rules/own/preview", _kernel)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, await ChangeAsync(viewer, rule, _kernel));
        Assert.Equal(HttpStatusCode.Forbidden, await DeleteAsync(viewer, rule));
        Assert.Equal(HttpStatusCode.Unauthorized, (await _host.CreateVisitor().SendAsync("GET", "api/rules/own")).Status);
        Assert.Equivalent(rule, Assert.Single(await GetRulesAsync()), strict: true);
    }

    private JsonObject AddBuild() => _host.Hub.AddBuild("APPLICATION", "Orders", "1", tags: "env:test");

    private JsonObject AddFinding(JsonObject build, string number = Number, string severity = "LOW", double? likelihood = 0.001)
    {
        var component = _host.Hub.Server.Components[FakeHub.GetId(build)].FirstOrDefault() ?? _host.Hub.AddComponent(build, "linux-libc-dev", "6.8", Kernel);
        return _host.Hub.AddFinding(build, component, number, severity, likelihood: likelihood);
    }

    private void ReadAgain() => _host.Time.Now += HubReader.Lifetime + TimeSpan.FromSeconds(1);

    // Nobody stays signed in for so long
    private async Task GoToAsync(DateTimeOffset time)
    {
        _host.Time.Now = time;
        _administrator = _host.CreateVisitor();
        Assert.Equal(HttpStatusCode.OK, (await _administrator.SignInAsync("admin", SignInHost.Password, _app.GetCode())).Status);
    }

    private static OwnRuleRequest CreateRequest(RuleScope scope, string name = "Mine", string reason = "Because", uint? version = null) => new() { Name = name, Reason = reason, Scope = scope, Version = version };

    private async Task CreateAsync(RuleScope scope, string name = "Mine", string reason = "Because") =>
        Assert.Equal(HttpStatusCode.NoContent, (await _administrator.SendAsync("POST", "api/rules/own", CreateRequest(scope, name, reason))).Status);

    private static async Task<HttpStatusCode> ChangeAsync(Visitor visitor, OwnRuleInfo rule, RuleScope scope, string name = "Mine") =>
        (await visitor.SendAsync("PUT", $"api/rules/own/{rule.Id}", CreateRequest(scope, name, version: rule.Version))).Status;

    private static async Task<HttpStatusCode> DeleteAsync(Visitor visitor, OwnRuleInfo rule) => (await visitor.SendAsync("DELETE", $"api/rules/own/{rule.Id}?version={rule.Version}")).Status;

    private Task<RuleCounts> PreviewAsync(RuleScope scope) => _administrator.GetAsync<RuleCounts>("POST", "api/rules/own/preview", scope);

    private Task<IReadOnlyList<OwnRuleInfo>> GetRulesAsync() => GetAsync<IReadOnlyList<OwnRuleInfo>>("rules/own");

    private async Task<List<AuditLine>> GetLogAsync() => [.. (await _administrator.GetAsync<AuditPage>("GET", "api/audit")).Lines.Where(x => x.Action.EndsWith("a rule", StringComparison.Ordinal))];

    private Task ExecuteAsync(string statement) => _host.UseAsync(x => x.GetRequiredService<VardhallDbContext>().Database.ExecuteSqlRawAsync(statement, TestContext.Current.CancellationToken));

    private async Task<T> GetAsync<T>(string address) => (await _administrator.GetAsync<Answer<T>>("GET", $"api/{address}")).Content;
}
