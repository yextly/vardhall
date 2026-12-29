using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Hub.Decisions;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Rules;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>The rules that people write, while they only count and while they are on.</summary>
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
        Assert.All(list.Items, x => Assert.Equal((false, 0), (x.IsUrgent, x.Rules.Count)));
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
        await GoToAsync(_host.Time.Now + InstanceLimits.Default.RuleSourceAge + HubReader.Lifetime);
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

    /// <summary>Somebody went back from a newer version. It could say that something is urgent.</summary>
    [Theory]
    [InlineData("\"Mode\" = 'Sometimes'")]
    [InlineData("\"Mode\" = 'On', \"Scope\" = '[]'")]
    public async Task ARuleThatIsOnAndCannotBeUsedStopsEveryOther(string change)
    {
        AddFinding(AddBuild());
        var (editor, _, _) = await _host.AddAsync(_administrator, "eddie", Role.Editor);
        Assert.Equal(HttpStatusCode.NoContent, (await _administrator.SendAsync("PUT", $"api/rules/{RuleKind.LowRisk}", new RuleChange(CheckMode.On))).Status);
        await CreateAsync(_urgent, "Passwords");
        await TurnOnAsync(_kernel, "Kernel headers");
        Assert.Equal(1, (await GetAsync<FindingList>("vulnerabilities")).SetAside);

        await ExecuteAsync($"""UPDATE own_rules SET {change} WHERE "Name" = 'Passwords'""");

        var list = await _administrator.GetAsync<Answer<FindingList>>("GET", "api/vulnerabilities");
        Assert.Equal((1, 0), (list.Content.Total, list.Content.SetAside));
        Assert.Contains(list.Problems, x => x.Contains("\"Passwords\"", StringComparison.Ordinal));
        Assert.Null(Assert.Single(await GetAsync<IReadOnlyList<RuleStatus>>("rules")).Matching);
        Assert.Null((await PreviewAsync(_kernel)).Matching);
        var rule = (await GetRulesAsync())[1];
        Assert.Equal((true, null, null), (rule.IsOn, rule.Scope, rule.Counts));
        Assert.Equal(HttpStatusCode.Conflict, await SetAsync(_administrator, rule, CheckMode.Off));
        Assert.Equal(HttpStatusCode.Forbidden, await DeleteAsync(editor, rule));
        Assert.Equal(HttpStatusCode.Conflict, await ChangeAsync(_administrator, rule, _urgent));

        Assert.Equal(HttpStatusCode.NoContent, await DeleteAsync(_administrator, rule));
        Assert.Equal(1, (await GetAsync<FindingList>("vulnerabilities")).SetAside);
    }

    [Fact]
    public async Task ItSetsAsideWhenItIsOn()
    {
        var build = AddBuild();
        AddFinding(build);
        AddFinding(build, "CVE-2026-2", "HIGH");
        AddFinding(build, "CVE-2026-3", likelihood: null);
        var rule = await TurnOnAsync(_kernel, "Kernel headers");

        Assert.Equal((CheckMode.On, true, null), (rule.Mode, rule.IsOn, rule.Protects));
        // It does not ask about the likelihood, and it is not known
        Assert.Equal((1, 1, 1), (rule.Counts!.Matching, rule.Counts!.MatchingInUse, rule.Counts!.MissingValues));
        var list = await GetAsync<FindingList>("vulnerabilities");
        Assert.Equal((2, 1, null), (list.Total, list.SetAside, list.WouldSetAside));
        var aside = await GetAsync<FindingList>("vulnerabilities?setAside=true");
        Assert.Equal(new RuleMark("Kernel headers", "Because", RuleEffect.SetAside), Assert.Single(Assert.Single(aside.Items).Rules));
        var overview = await GetAsync<Overview>("overview");
        Assert.Equal((2, 1), (overview.FindingsInUse, overview.SetAsideInUse));
        var page = await GetAsync<BuildDetail>($"builds/{FakeHub.GetId(build)}");
        Assert.Equal(2, page.OpenFindings);
        Assert.Equal(["Kernel headers"], Assert.Single(Assert.Single(page.Components).SetAside).Rules);
        Assert.Equal((false, true), (await GetStateAsync()));

        Assert.Equal(HttpStatusCode.NoContent, await SetAsync(_administrator, rule, CheckMode.Count));
        Assert.Equal((3, 0), await CountAsync());
        Assert.Equal(HttpStatusCode.NoContent, await SetAsync(_administrator, Assert.Single(await GetRulesAsync()), CheckMode.Off));
        rule = Assert.Single(await GetRulesAsync());
        Assert.Equal((CheckMode.Off, false), (rule.Mode, rule.IsOn));
        Assert.Equal(["Turned off a rule", "Set a rule to only count", "Turned on a rule", "Created a rule"], (await GetLogAsync()).Select(x => x.Action));

        async Task<(bool, bool)> GetStateAsync()
        {
            var detail = await GetFindingAsync();
            return (detail.Summary.IsUrgent, Assert.Single(detail.Builds).IsSetAside);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UrgentWinsOverEveryRule(bool isBuiltIn)
    {
        AddFinding(AddBuild());
        if (isBuiltIn)
        {
            await SetLowRiskAsync(CheckMode.On);
        }
        else
        {
            await TurnOnAsync(_kernel, "Kernel headers");
        }

        Assert.Equal((0, 1), await CountAsync());

        var rule = await TurnOnAsync(_urgent, "Passwords");

        Assert.Equal((1, 0), await CountAsync());
        Assert.Equal(1, rule.Protects);
        var list = await GetAsync<FindingList>("vulnerabilities?urgent=true");
        var finding = Assert.Single(list.Items);
        Assert.Equal((1, true, Severity.Low), (list.Urgent, finding.IsUrgent, finding.Rating.Severity));
        Assert.Equal(new RuleMark("Passwords", "Because", RuleEffect.Urgent), Assert.Single(finding.Rules));
        if (isBuiltIn)
        {
            Assert.Equal(0, Assert.Single(await GetAsync<IReadOnlyList<RuleStatus>>("rules")).Matching);
        }
        else
        {
            Assert.Equal(0, (await GetRulesAsync())[0].Counts!.Matching);
        }

        // Another one marks it too, so without this one it would be open as well
        await TurnOnAsync(_urgent, "Second");
        Assert.All((await GetRulesAsync()).Where(x => x.Scope!.Effect == RuleEffect.Urgent), x => Assert.Equal(0, x.Protects));
    }

    [Fact]
    public async Task UrgentWinsWhileTheRuleForLowRiskOnlyCounts()
    {
        AddFinding(AddBuild());
        await SetLowRiskAsync(CheckMode.Count);
        Assert.Equal(1, (await GetAsync<FindingList>("vulnerabilities")).WouldSetAside);

        await TurnOnAsync(_urgent);

        Assert.Equal(0, (await GetAsync<FindingList>("vulnerabilities")).WouldSetAside);
    }

    [Fact]
    public async Task TwoRulesInDifferentModesAreNotAddedTogether()
    {
        var build = AddBuild();
        AddFinding(build);
        AddFinding(build, "CVE-2026-2", "MEDIUM");
        await TurnOnAsync(_kernel with { HighestSeverity = Severity.Low }, "First");
        await CreateAsync(_kernel, "Second");

        Assert.Equal((1, 1), await CountAsync());
        Assert.Equal("First", Assert.Single(Assert.Single((await GetAsync<FindingList>("vulnerabilities?setAside=true")).Items).Rules).Name);
        Assert.Empty(Assert.Single((await GetAsync<FindingList>("vulnerabilities")).Items).Rules);
        Assert.Equal([1, 2], (await GetRulesAsync()).Select(x => x.Counts!.Matching!.Value));
    }

    /// <summary>What the rule for low risk matches is not only what is open.</summary>
    [Fact]
    public async Task ARuleThatIsOnTakesLinesFromTheRuleForLowRiskThatCounts()
    {
        AddFinding(AddBuild());
        await SetLowRiskAsync(CheckMode.Count);
        await TurnOnAsync(_kernel);

        var list = await GetAsync<FindingList>("vulnerabilities");
        Assert.Equal((0, 1, 0), (list.Total, list.SetAside, list.WouldSetAside));
        Assert.Equal(1, Assert.Single(await GetAsync<IReadOnlyList<RuleStatus>>("rules")).Matching);
        Assert.Equal("Mine", Assert.Single((await GetFindingAsync()).Summary.Rules).Name);
    }

    [Fact]
    public async Task ARuleThatIsOnCountsOnlyInItsProducts()
    {
        AddFinding(AddBuild());
        AddFinding(_host.Hub.AddBuild("CONTAINER", "registry.example/shop", "1", tags: "env:test"));
        AddFinding(_host.Hub.AddBuild("CONTAINER", "other.example/shop", "1", tags: "env:test"));
        await TurnOnAsync(_kernel with { IsEverywhere = false, Products = [new() { Kind = BuildKind.Container, Name = "registry.example/shop" }] });

        Assert.Equal(["Orders", "other.example/shop"], (await GetFindingAsync()).Builds.Where(x => !x.IsSetAside).Select(x => x.Build.Name).Order(StringComparer.Ordinal));
        // The same line is in both, because it is open in some of the builds
        Assert.Equal((1, 1), await CountAsync());
    }

    [Fact]
    public async Task ADecisionComesBeforeARuleThatIsOn()
    {
        AddFinding(AddBuild());
        await TurnOnAsync(_urgent);
        var decision = new DecisionRequest(Number, Kernel, DecisionKind.NotAffected, DecisionScope.Everywhere, null, "x", null);
        Assert.Equal(HttpStatusCode.NoContent, (await _administrator.SendAsync("POST", "api/decisions", decision)).Status);

        Assert.Equal((0, 0), await CountAsync());
        var detail = await GetFindingAsync();
        Assert.Equal((false, 0), (detail.Summary.IsUrgent, detail.Summary.Rules.Count));
    }

    [Fact]
    public async Task ItNeverSetsAsideWhatAttackersUsedOnce()
    {
        var finding = AddFinding(AddBuild());
        await TurnOnAsync(_kernel);
        Assert.Equal((0, 1), await CountAsync());

        foreach (var isExploited in new[] { true, false })
        {
            finding["vulnerability"]!["isKev"] = isExploited;
            ReadAgain();
            Assert.Equal((1, 0), await CountAsync());
        }

        Assert.True((await GetFindingAsync()).IsKeptFromRule);
    }

    /// <summary>What a rule sets aside comes back when nobody knows whether attackers use it. What is urgent stays urgent.</summary>
    [Fact]
    public async Task ASourceThatIsSilentForTooLongStopsOnlyWhatIsSetAside()
    {
        AddFinding(AddBuild());
        AddFinding(_host.Hub.AddBuild("CONTAINER", "registry.example/shop", "1", tags: "env:test"), "CVE-2026-2");
        await TurnOnAsync(_kernel, "Kernel headers");
        await TurnOnAsync(_urgent with { IsEverywhere = false, Products = [new() { Kind = BuildKind.Container, Name = "registry.example/shop" }] }, "Passwords");
        Assert.Equal((1, 1), await CountAsync());

        await _host.StopPluginAsync();
        await GoToAsync(_host.Time.Now + InstanceLimits.Default.RuleSourceAge + HubReader.Lifetime);
        await _administrator.GetAsync<Answer<IReadOnlyList<PluginStatus>>>("GET", "api/plugins");

        var list = await _administrator.GetAsync<Answer<FindingList>>("GET", "api/vulnerabilities");
        Assert.Equal((2, 0, 1), (list.Content.Total, list.Content.SetAside, list.Content.Urgent));
        Assert.Contains(list.Problems, x => x.StartsWith("No rule sets anything aside now", StringComparison.Ordinal));
        Assert.All(await GetRulesAsync(), x => Assert.Equal((null, null), (x.Counts!.Matching, x.Protects)));
        Assert.Null((await GetAsync<FindingList>("vulnerabilities?setAside=true")).Counts);
    }

    [Fact]
    public async Task AfterItsLastDayItDoesNothing()
    {
        AddFinding(AddBuild());
        var today = DateOnly.FromDateTime(_host.Time.Now.UtcDateTime);
        await TurnOnAsync(_kernel with { LastDay = today }, "Kernel headers");
        await CreateAsync(_kernel with { LastDay = today }, "Second");
        Assert.Equal((0, 1), await CountAsync());

        await GoToAsync(new DateTimeOffset(today.AddDays(1), TimeOnly.MinValue, TimeSpan.Zero));

        Assert.Equal((1, 0), await CountAsync());
        Assert.Empty((await _administrator.GetAsync<Answer<FindingList>>("GET", "api/vulnerabilities")).Problems);
        Assert.Equal(HttpStatusCode.BadRequest, await SetAsync(_administrator, (await GetRulesAsync())[1], CheckMode.On));
    }

    [Fact]
    public async Task OnlyAnAdministratorTurnsItOnAndChangesItThen()
    {
        AddFinding(AddBuild());
        var (editor, _, _) = await _host.AddAsync(_administrator, "eddie", Role.Editor);
        var (viewer, _, _) = await _host.AddAsync(_administrator, "vera", Role.Viewer);
        await CreateAsync(_kernel);
        var seen = Assert.Single(await GetRulesAsync());

        Assert.Equal(HttpStatusCode.Forbidden, await SetAsync(editor, seen, CheckMode.On));
        Assert.Equal(HttpStatusCode.Forbidden, await SetAsync(viewer, seen, CheckMode.Off));
        Assert.Equal(HttpStatusCode.BadRequest, (await _administrator.SendAsync("PUT", $"api/rules/own/{seen.Id}/mode", new OwnRuleChange(null, seen.Version))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await _administrator.SendAsync("PUT", $"api/rules/own/{seen.Id}/mode", new OwnRuleChange((CheckMode)9, seen.Version))).Status);
        Assert.Equal(HttpStatusCode.NoContent, await SetAsync(editor, seen, CheckMode.Off));
        // Somebody else changed it since then
        Assert.Equal(HttpStatusCode.Conflict, await SetAsync(_administrator, seen, CheckMode.On));
        Assert.Equal((1, 0), await CountAsync());

        Assert.Equal(HttpStatusCode.NoContent, await SetAsync(_administrator, Assert.Single(await GetRulesAsync()), CheckMode.On));
        var rule = Assert.Single(await GetRulesAsync());
        Assert.Equal(HttpStatusCode.Forbidden, await SetAsync(editor, rule, CheckMode.Off));
        Assert.Equal(HttpStatusCode.Forbidden, await ChangeAsync(editor, rule, _kernel));
        Assert.Equal(HttpStatusCode.Forbidden, await DeleteAsync(editor, rule));
        Assert.Equal((0, 1), await CountAsync());
        Assert.Equal(HttpStatusCode.NoContent, await DeleteAsync(_administrator, rule));
        Assert.Equal((1, 0), await CountAsync());
    }

    [Fact]
    public async Task AChangeOfWhatItSetsAsideHasToBeTurnedOnAgain()
    {
        AddFinding(AddBuild());
        var rule = await TurnOnAsync(_kernel, "Kernel headers");

        Assert.Equal(HttpStatusCode.NoContent, await ChangeAsync(_administrator, rule, _kernel, "Another name"));
        rule = Assert.Single(await GetRulesAsync());
        Assert.Equal((CheckMode.On, "Another name"), (rule.Mode, rule.Name));
        Assert.Equal("Another name", Assert.Single((await GetFindingAsync()).Summary.Rules).Name);

        Assert.Equal(HttpStatusCode.NoContent, await ChangeAsync(_administrator, rule, _kernel with { HighestSeverity = Severity.Low }));
        Assert.Equal(CheckMode.Count, Assert.Single(await GetRulesAsync()).Mode);
        Assert.Equal((1, 0), await CountAsync());
        var line = (await GetLogAsync())[0];
        Assert.Equal(("On", "Count"), ((string?)JsonNode.Parse(line.Before!)!["mode"], (string?)JsonNode.Parse(line.After!)!["mode"]));
    }

    [Fact]
    public async Task AChangeOfWhatIsUrgentStaysOn()
    {
        AddFinding(AddBuild());
        var rule = await TurnOnAsync(_urgent);

        Assert.Equal(HttpStatusCode.NoContent, await ChangeAsync(_administrator, rule, _urgent with { LowestSeverity = Severity.Low }));

        Assert.Equal(CheckMode.On, Assert.Single(await GetRulesAsync()).Mode);
        Assert.True((await GetFindingAsync()).Summary.IsUrgent);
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

    [Fact]
    public async Task ARuleSetsAsideWhatIsHighOnlyBelowTheLimit()
    {
        AddFinding(AddBuild(), severity: "HIGH", likelihood: 0.02);
        await TurnOnAsync(_kernel with { HighestSeverity = Severity.Critical });
        Assert.Equal((1, 0), await CountAsync());

        await SignInHost.SetLimitsAsync(_administrator, (LimitNames.SevereLikelihood, 2.01m));
        Assert.Equal((0, 1), await CountAsync());

        await SignInHost.SetLimitsAsync(_administrator, (LimitNames.SevereLikelihood, 2));
        Assert.Equal((1, 0), await CountAsync());
    }

    /// <summary>A rule stays usable when the limit goes below it. It would otherwise stop every rule.</summary>
    [Fact]
    public async Task ARuleCanAskForLessThanTheLimitOfTheInstance()
    {
        var build = AddBuild();
        AddFinding(build, likelihood: 0.12);
        AddFinding(build, "CVE-2026-2", likelihood: 0.05);
        var scope = _kernel with { LikelihoodBelowPercent = 15 };
        Assert.Equal(HttpStatusCode.BadRequest, (await _administrator.SendAsync("POST", "api/rules/own", CreateRequest(scope))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await _administrator.SendAsync("POST", "api/rules/own/preview", scope)).Status);

        await SignInHost.SetLimitsAsync(_administrator, (LimitNames.UrgentLikelihood, 16));
        var rule = await TurnOnAsync(scope);
        Assert.Equal((0, 2), await CountAsync());

        await SignInHost.SetLimitsAsync(_administrator, (LimitNames.UrgentLikelihood, 10));
        Assert.Equal((1, 1), await CountAsync());
        Assert.Equal(1, Assert.Single(await GetRulesAsync()).Counts!.Matching);
        Assert.Equal(HttpStatusCode.BadRequest, await ChangeAsync(_administrator, rule, scope, "Other"));
        Assert.Equal(HttpStatusCode.NoContent, await ChangeAsync(_administrator, rule, scope with { LikelihoodBelowPercent = 9 }, "Other"));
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

    private async Task<OwnRuleInfo> TurnOnAsync(RuleScope scope, string name = "Mine")
    {
        await CreateAsync(scope, name);
        Assert.Equal(HttpStatusCode.NoContent, await SetAsync(_administrator, (await GetRulesAsync()).Single(x => x.Name == name), CheckMode.On));
        return (await GetRulesAsync()).Single(x => x.Name == name);
    }

    private static async Task<HttpStatusCode> SetAsync(Visitor visitor, OwnRuleInfo rule, CheckMode mode) =>
        (await visitor.SendAsync("PUT", $"api/rules/own/{rule.Id}/mode", new OwnRuleChange(mode, rule.Version))).Status;

    private async Task SetLowRiskAsync(CheckMode mode) =>
        Assert.Equal(HttpStatusCode.NoContent, (await _administrator.SendAsync("PUT", $"api/rules/{RuleKind.LowRisk}", new RuleChange(mode))).Status);

    private async Task<(int Open, int SetAside)> CountAsync()
    {
        var list = await GetAsync<FindingList>("vulnerabilities");
        return (list.Total, list.SetAside);
    }

    private Task<FindingDetail> GetFindingAsync() => GetAsync<FindingDetail>($"vulnerability?vulnerability={Number}&component={Uri.EscapeDataString(Kernel)}");

    private static async Task<HttpStatusCode> DeleteAsync(Visitor visitor, OwnRuleInfo rule) => (await visitor.SendAsync("DELETE", $"api/rules/own/{rule.Id}?version={rule.Version}")).Status;

    private Task<RuleCounts> PreviewAsync(RuleScope scope) => _administrator.GetAsync<RuleCounts>("POST", "api/rules/own/preview", scope);

    private Task<IReadOnlyList<OwnRuleInfo>> GetRulesAsync() => GetAsync<IReadOnlyList<OwnRuleInfo>>("rules/own");

    private async Task<List<AuditLine>> GetLogAsync() => [.. (await _administrator.GetAsync<AuditPage>("GET", "api/audit")).Lines.Where(x => x.Action.Contains("a rule", StringComparison.Ordinal))];

    private Task ExecuteAsync(string statement) => _host.UseAsync(x => x.GetRequiredService<VardhallDbContext>().Database.ExecuteSqlRawAsync(statement, TestContext.Current.CancellationToken));

    private async Task<T> GetAsync<T>(string address) => (await _administrator.GetAsync<Answer<T>>("GET", $"api/{address}")).Content;
}
