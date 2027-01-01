using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Decisions;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>What a decision about a finding hides, for whom and until when.</summary>
public sealed class DecisionTests : IAsyncLifetime
{
    private const string Number = "CVE-2026-1";
    private const string Quill = "pkg:nuget/Quill@1.0";

    private SignInHost _host = null!;
    private Visitor _administrator = null!;

    private DateOnly Today => DateOnly.FromDateTime(_host.Time.Now.UtcDateTime);

    public async ValueTask InitializeAsync()
    {
        _host = await SignInHost.StartAsync();
        (_administrator, _) = await _host.SignInFirstAsync();
    }

    // Null when there is no database, and the test was skipped
    public ValueTask DisposeAsync() => _host?.DisposeAsync() ?? ValueTask.CompletedTask;

    [Fact]
    public async Task ADecisionAboutABuildCountsOnlyThere()
    {
        var first = AddBuild("Orders", "1");
        AddBuild("Orders", "2");
        AddBuild("Billing", "1");

        await DecideAsync(DecisionScope.Build, first);

        Assert.Equal(["Billing 1", "Orders 2"], await GetOpenAsync());
        var finding = await GetFindingAsync();
        Assert.Equal(["Orders 1"], finding.Builds.Where(x => x.IsDecided).Select(x => $"{x.Build.Name} {x.Build.Version}"));
        var decision = Assert.Single(finding.Decisions);
        Assert.Equal((DecisionState.Active, "admin", "Never called"), (decision.State, decision.MadeBy, decision.Reason));
    }

    [Fact]
    public async Task ADecisionAboutAProductCountsForLaterBuildsAndForNothingElse()
    {
        var first = AddBuild("Orders", "1");
        AddBuild("Orders", "1", "CONTAINER");
        AddBuild("Billing", "1");

        await DecideAsync(DecisionScope.Product, first);
        AddBuild("orders", "2");
        AddBuild("Orders", "3", component: ("Quill", "2.0"));
        ReadAgain();

        Assert.Equal(["Billing 1", "Orders 1"], await GetOpenAsync());
        Assert.Equal(BuildKind.Container, (await GetFindingAsync()).Builds.Single(x => !x.IsDecided && x.Build.Name == "Orders").Build.Kind);
        // Another version of the component was not looked at
        Assert.Equal(["pkg:nuget/Quill@1.0", "pkg:nuget/Quill@2.0"], (await GetListAsync("")).Items.Select(x => x.Component).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ADecisionAboutAnApplicationDoesNotCountForAClusterWithTheSameName()
    {
        var application = AddBuild("edge", "1");
        AddBuild("edge", "1", "PLATFORM")["purl"] = "pkg:k8s/k8s.io%2Fkubernetes@1.33.4";

        await DecideAsync(DecisionScope.Product, application);

        Assert.Equal(["edge 1"], await GetOpenAsync());
        Assert.Equal(BuildKind.Cluster, (await GetFindingAsync()).Builds.Single(x => !x.IsDecided).Build.Kind);
    }

    [Theory]
    [InlineData("APPLICATION", BuildKind.Vm)]
    [InlineData("DEVICE", BuildKind.Application)]
    public async Task ADecisionAboutAVmIsOnlyForVms(string decided, BuildKind open)
    {
        var builds = new Dictionary<string, JsonObject> { ["APPLICATION"] = AddBuild("web-01", "1"), ["DEVICE"] = AddBuild("web-01", "(vm)", "DEVICE") };

        await DecideAsync(DecisionScope.Product, builds[decided]);

        Assert.Equal(open, (await GetFindingAsync()).Builds.Single(x => !x.IsDecided).Build.Kind);
    }

    [Fact]
    public async Task WhatAnOldDecisionDoesNotCoverCanBeDecided()
    {
        const string Old = "GHSA-aaaa-bbbb-cccc";
        var orders = _host.Hub.AddBuild("APPLICATION", "Orders", "1", tags: "env:test");
        var component = _host.Hub.AddComponent(orders, "Quill", "1.0", Quill);
        var finding = _host.Hub.AddFinding(orders, component, Old, source: "GITHUB");
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(_administrator, Create(DecisionScope.Everywhere, null) with { Vulnerability = Old }));

        // Now it has a number, and another source reports only that one
        _host.Hub.Findings.Remove(finding);
        _host.Hub.AddFinding(orders, component, Old, source: "GITHUB", alias: new JsonObject { ["cveId"] = Number, ["ghsaId"] = Old });
        _host.Hub.AddFinding(orders, component, Number);
        ReadAgain();
        Assert.Equal(1, (await GetListAsync("")).Total);

        await DecideAsync(DecisionScope.Everywhere, null);

        Assert.Equal(0, (await GetListAsync("")).Total);
        Assert.Equal(HttpStatusCode.Conflict, await SendAsync(_administrator, Create(DecisionScope.Everywhere, null)));
    }

    [Fact]
    public async Task AProductCanBeDecidedWhileOneOfItsBuildsIsOpen()
    {
        const string Old = "GHSA-aaaa-bbbb-cccc";
        var first = _host.Hub.AddBuild("APPLICATION", "Orders", "1", tags: "env:test");
        var finding = _host.Hub.AddFinding(first, _host.Hub.AddComponent(first, "Quill", "1.0", Quill), Old, source: "GITHUB");
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(_administrator, Create(DecisionScope.Product, first) with { Vulnerability = Old }));

        _host.Hub.Findings.Remove(finding);
        _host.Hub.AddFinding(first, _host.Hub.AddComponent(first, "Quill", "1.0", Quill), Old, source: "GITHUB", alias: new JsonObject { ["cveId"] = Number, ["ghsaId"] = Old });
        AddBuild("Orders", "2");
        ReadAgain();
        Assert.Equal(["Orders 2"], await GetOpenAsync());

        await DecideAsync(DecisionScope.Product, first);

        Assert.Empty(await GetOpenAsync());
    }

    [Fact]
    public async Task TwoPeopleCannotMakeTheSameDecision()
    {
        AddBuild("Orders", "1");
        // Read before, so both only wait for the database
        await GetFindingAsync();

        List<Task<HttpStatusCode>> both;
        await using (await _host.Database.LockAsync("decisions"))
        {
            both = [SendAsync(_administrator, Create(DecisionScope.Everywhere, null)), SendAsync(_administrator, Create(DecisionScope.Everywhere, null))];
            await _host.Database.WaitForLocksAsync(2);
        }

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Conflict], (await Task.WhenAll(both)).Order());
    }

    [Fact]
    public async Task ADecisionForEverywhereCoversEveryNumberOfTheProblem()
    {
        var alias = new JsonObject { ["cveId"] = Number, ["ghsaId"] = "GHSA-aaaa-bbbb-cccc" };
        var orders = _host.Hub.AddBuild("APPLICATION", "Orders", "1", tags: "env:test");
        var component = _host.Hub.AddComponent(orders, "Quill", "1.0", Quill);
        _host.Hub.AddFinding(orders, component, Number, alias: alias.DeepClone().AsObject());
        _host.Hub.AddFinding(orders, component, "GHSA-aaaa-bbbb-cccc", source: "GITHUB", alias: alias);
        _host.Hub.AddFinding(orders, component, "CVE-2026-2");

        await DecideAsync(DecisionScope.Everywhere, null);

        Assert.Equal(["CVE-2026-2"], (await GetListAsync("")).Items.Select(x => x.Vulnerability));
        Assert.Equal([Number], (await GetListAsync("&decided=true")).Items.Select(x => x.Vulnerability));
        Assert.Equal(1, (await GetListAsync("")).Decided);
        var overview = (await _administrator.GetAsync<Answer<Overview>>("GET", "api/overview")).Content;
        Assert.Equal((1, 1), (overview.FindingsInUse, overview.DecidedInUse));
    }

    [Theory]
    [InlineData("CVE-2026-1", "CVE-2026-1", "CVE-2026-1", true)]
    [InlineData("GHSA-a", "CVE-2026-1", "CVE-2026-1,GHSA-a", true)]
    // From before Vardhall knew that both are the same
    [InlineData("UBUNTU-CVE-2026-1", "CVE-2026-1", "UBUNTU-CVE-2026-1,CVE-2026-1", true)]
    [InlineData("CVE-2026-2", "CVE-2026-1", "CVE-2026-1,CVE-2026-2", false)]
    [InlineData("GHSA-b", "CVE-2026-1", "CVE-2026-1,GHSA-a", false)]
    [InlineData("GHSA-a", "CVE-2026-1", "GHSA-a,CVE-2026-1,CVE-2026-2", false)]
    public void TwoCveNumbersAreNeverTheSameProblem(string decided, string id, string names, bool isSame)
    {
        var decision = new Decision { Id = Guid.NewGuid(), Vulnerability = decided, Component = Quill, Kind = DecisionKind.NotAffected, Scope = DecisionScope.Everywhere, Reason = "x", MadeBy = "x", MadeAt = default };
        var finding = new Finding
        {
            Project = Guid.NewGuid(),
            Component = new ComponentName { Name = "Quill", Version = "1.0", Purl = Quill },
            Vulnerability = new Vulnerability { Id = id, Name = id, Names = names.Split(','), Source = "NVD" },
        };

        Assert.Equal(isSame, DecisionRules.IsAbout(decision, finding, Reading.LinkedNumbers.FindShared([finding])));
    }

    [Fact]
    public async Task AnAcceptedRiskIsOpenAgainAfterItsLastDay()
    {
        AddBuild("Orders", "1");
        await DecideAsync(DecisionScope.Everywhere, null, DecisionKind.RiskAccepted, Today.AddDays(1));

        // Sessions end after eight hours, so somebody else looks
        var reader = (await _administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest("reader", KeyPurpose.Read, Today.AddDays(30)))).Key;
        var visitor = _host.CreateVisitor();
        visitor.Key = reader;
        _host.Time.Now = new DateTimeOffset(Today.AddDays(1), new TimeOnly(23, 59), TimeSpan.Zero);
        Assert.Equal(0, (await GetListAsync("", visitor)).Total);

        _host.Time.Now += TimeSpan.FromMinutes(2);

        Assert.Equal(1, (await GetListAsync("", visitor)).Total);
        var finding = (await visitor.GetAsync<Answer<FindingDetail>>("GET", FindingAddress)).Content;
        Assert.Equal(DecisionState.Ended, Assert.Single(finding.Decisions).State);
        Assert.False(Assert.Single(finding.Builds).IsDecided);
    }

    [Fact]
    public async Task AnAcceptedRiskIsOpenAgainWhenAttackersStartToUseIt()
    {
        AddBuild("Orders", "1", tags: "env:test");
        await DecideAsync(DecisionScope.Everywhere, null, DecisionKind.RiskAccepted, Today.AddDays(30));
        Assert.Equal(0, (await GetListAsync("")).Total);

        StartAttacks();

        var list = await GetListAsync("");
        Assert.Equal((1, 0, 0), (list.Total, list.Decided, list.NeedNewLook));
        var finding = await GetFindingAsync();
        Assert.Equal((DecisionState.Reopened, true), (Assert.Single(finding.Decisions).State, finding.Decisions[0].IsFromBeforeAttackers));
        Assert.False(Assert.Single(finding.Builds).IsDecided);

        // Now the person knows it. The old decision is not in the way
        Assert.Equal(HttpStatusCode.Conflict, await SendAsync(_administrator, Create(DecisionScope.Everywhere, null) with { Kind = DecisionKind.RiskAccepted, EndsOn = Today.AddDays(30) }));
        await DecideAsync(DecisionScope.Everywhere, null, DecisionKind.RiskAccepted, Today.AddDays(30), isExploited: true);

        Assert.Equal((0, 0), ((await GetListAsync("")).Total, (await GetListAsync("")).NeedNewLook));
        Assert.Equal([DecisionState.Active, DecisionState.Replaced], (await GetFindingAsync()).Decisions.Select(x => x.State));
        Assert.Equal(HttpStatusCode.Conflict, await SendAsync(_administrator, Create(DecisionScope.Everywhere, null) with { IsExploited = true }));
        var lines = (await _administrator.GetAsync<AuditPage>("GET", "api/audit")).Lines.Select(x => x.Action);
        Assert.Single(lines, x => x.StartsWith("Accepted the risk of a vulnerability that attackers use, until", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WhatIsNotAffectedNeedsANewLookWhenAttackersStartToUseIt()
    {
        AddBuild("Orders", "1", tags: "env:test");
        AddBuild("Billing", "1", tags: "env:test");
        await DecideAsync(DecisionScope.Everywhere, null);
        Assert.Equal((0, 0), ((await GetListAsync("")).NeedNewLook, (await GetListAsync("&lookAgain=true")).Total));

        StartAttacks();

        var list = await GetListAsync("");
        Assert.Equal((0, 1, 1), (list.Total, list.Decided, list.NeedNewLook));
        Assert.True(Assert.Single((await GetListAsync("&lookAgain=true")).Items).NeedsNewLook);
        var overview = (await _administrator.GetAsync<Answer<Overview>>("GET", "api/overview")).Content;
        Assert.Equal((0, 1, 1), (overview.FindingsInUse, overview.DecidedInUse, overview.NeedNewLookInUse));
        var finding = await GetFindingAsync();
        Assert.Equal((DecisionState.Active, true), (Assert.Single(finding.Decisions).State, finding.Decisions[0].IsFromBeforeAttackers));
        Assert.All(finding.Builds, x => Assert.True(x.IsDecided && x.NeedsNewLook));

        // A new look at one of the builds is not one at the other
        await DecideAsync(DecisionScope.Build, _host.Hub.Server.Projects[0], isExploited: true);
        Assert.Equal(["Billing"], (await GetFindingAsync()).Builds.Where(x => x.NeedsNewLook).Select(x => x.Build.Name));
        Assert.Equal(1, (await GetListAsync("&lookAgain=true")).Total);

        await DecideAsync(DecisionScope.Everywhere, null, isExploited: true);
        list = await GetListAsync("&lookAgain=true");
        Assert.Equal((0, 1, 0), (list.Total, list.Decided, list.NeedNewLook));
    }

    [Theory]
    [InlineData(DecisionKind.RiskAccepted)]
    [InlineData(DecisionKind.NotAffected)]
    public async Task AnOlderDecisionDoesNotComeBackWhenTheNewerOneEnds(DecisionKind kind)
    {
        AddBuild("Orders", "1", tags: "env:test");
        await DecideAsync(DecisionScope.Everywhere, null);
        StartAttacks();
        await GetListAsync("");
        await DecideAsync(DecisionScope.Everywhere, null, kind, Today.AddDays(1), isExploited: true);
        Assert.Equal([DecisionState.Active, DecisionState.Replaced], (await GetFindingAsync()).Decisions.Select(x => x.State));
        var visitor = _host.CreateVisitor();
        visitor.Key = (await _administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest("reader", KeyPurpose.Read, Today.AddDays(30)))).Key;

        _host.Time.Now += TimeSpan.FromDays(2);

        var list = await GetListAsync("", visitor);
        Assert.Equal((1, 0, 0), (list.Total, list.Decided, list.NeedNewLook));
    }

    [Theory]
    [InlineData(DecisionKind.RiskAccepted, 1, 0)]
    [InlineData(DecisionKind.NotAffected, 0, 1)]
    public async Task WhatWasSeenStaysWhenTheSourceForgetsWhatAttackersUse(DecisionKind kind, int open, int newLook)
    {
        AddBuild("Orders", "1", tags: "env:test");
        await DecideAsync(DecisionScope.Everywhere, null, kind, Today.AddDays(30));
        StartAttacks();
        await GetListAsync("");

        SetAttacks(false);

        var list = await GetListAsync("");
        Assert.Equal((open, newLook), (list.Total, list.NeedNewLook));
        // Nobody says it now, and the old decision is still not in the way
        await DecideAsync(DecisionScope.Everywhere, null);
        list = await GetListAsync("");
        Assert.Equal((0, 0), (list.Total, list.NeedNewLook));
    }

    [Theory]
    [InlineData(DecisionKind.RiskAccepted, 1, 0)]
    [InlineData(DecisionKind.NotAffected, 0, 1)]
    public async Task AnAttackIsRememberedAlsoWhenNobodyOpensAPage(DecisionKind kind, int open, int newLook)
    {
        AddBuild("Orders", "1", tags: "env:test");
        await DecideAsync(DecisionScope.Everywhere, null, kind, Today.AddDays(30));
        StartAttacks();
        await _host.Services.GetRequiredService<AttackWatch>().RunOnceAsync(TestContext.Current.CancellationToken);

        SetAttacks(false);

        var list = await GetListAsync("");
        Assert.Equal((open, newLook), (list.Total, list.NeedNewLook));
    }

    [Fact]
    public async Task APageIsShownWhenTheDatabaseCannotKeepAnAttack()
    {
        AddBuild("Orders", "1", tags: "env:test");
        await DecideAsync(DecisionScope.Everywhere, null, DecisionKind.RiskAccepted, Today.AddDays(30));
        await _host.UseAsync(x => x.GetRequiredService<VardhallDbContext>().Database.ExecuteSqlRawAsync("ALTER TABLE decisions ADD CONSTRAINT full_disk CHECK (\"AttackedAt\" IS NULL)", TestContext.Current.CancellationToken));
        StartAttacks();

        Assert.Equal(1, (await GetListAsync("")).Total);
        Assert.Contains(_host.Lines, x => x.Contains("It is tried again", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ADecisionUnderANumberOfSeveralCveNumbersCountsForNoneOfThem()
    {
        const string Advisory = "GHSA-aaaa-bbbb-cccc";
        var orders = _host.Hub.AddBuild("APPLICATION", "Orders", "1", tags: "env:test");
        var library = _host.Hub.AddComponent(orders, "Quill", "1.0", Quill);
        _host.Hub.AddFinding(orders, library, Advisory, source: "GITHUB");
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(_administrator, Create(DecisionScope.Everywhere, null) with { Vulnerability = Advisory }));
        Assert.Empty((await GetListAsync("")).Items);

        _host.Hub.AddFinding(orders, library, Number, alias: new JsonObject { ["cveId"] = Number, ["ghsaId"] = Advisory });
        ReadAgain();
        Assert.Empty((await GetListAsync("")).Items);

        _host.Hub.AddFinding(orders, library, "CVE-2026-2", alias: new JsonObject { ["cveId"] = "CVE-2026-2", ["ghsaId"] = Advisory });
        ReadAgain();
        Assert.Equal([Number, "CVE-2026-2"], (await GetListAsync("")).Items.Select(x => x.Vulnerability));
    }

    [Fact]
    public async Task ThePluginsAreNotAskedInTheBackgroundWhileNoDecisionCounts()
    {
        AddBuild("Orders", "1", tags: "env:test");
        await DecideAsync(DecisionScope.Everywhere, null, DecisionKind.RiskAccepted, Today);
        ReadAgain();
        Assert.True(await IsAskedAsync());

        _host.Time.Now += TimeSpan.FromDays(1);
        Assert.False(await IsAskedAsync());

        async Task<bool> IsAskedAsync()
        {
            _host.Hub.Paths.Clear();
            await _host.Services.GetRequiredService<AttackWatch>().RunOnceAsync(TestContext.Current.CancellationToken);
            return !_host.Hub.Paths.IsEmpty;
        }
    }

    [Theory]
    [InlineData(DecisionKind.RiskAccepted, 1, 0)]
    [InlineData(DecisionKind.NotAffected, 0, 1)]
    public async Task WhatAttackersUseUnderALinkedNumberCountsForADecision(DecisionKind kind, int open, int newLook)
    {
        const string Advisory = "GHSA-aaaa-bbbb-cccc";
        var orders = _host.Hub.AddBuild("APPLICATION", "Orders", "1", tags: "env:test");
        _host.Hub.AddFinding(orders, _host.Hub.AddComponent(orders, "Quill", "1.0", Quill), Number, alias: new JsonObject { ["cveId"] = Number, ["ghsaId"] = Advisory });
        await DecideAsync(DecisionScope.Everywhere, null, kind, Today.AddDays(30));

        // Another component, and the record of the decided one does not say it
        _host.Hub.AddFinding(orders, _host.Hub.AddComponent(orders, "Ink", "1.0", "pkg:nuget/Ink@1.0"), Advisory, source: "GITHUB", isExploited: true);
        ReadAgain();

        var list = await GetListAsync("");
        Assert.Equal((1 + open, newLook), (list.Total, list.NeedNewLook));
        Assert.Equal(HttpStatusCode.Conflict, await SendAsync(_administrator, Create(DecisionScope.Everywhere, null)));
        await DecideAsync(DecisionScope.Everywhere, null, isExploited: true);
        Assert.Equal(1, (await GetListAsync("")).Total);
    }

    [Fact]
    public async Task AComponentIsOneLineWithTheNumbersOfItsVulnerabilities()
    {
        var used = AddBuild("Orders", "1", tags: "env:test");
        var other = AddBuild("Billing", "1", tags: "env:live");
        AddMore(used, "CVE-2026-2", isExploited: true);
        AddMore(other, "CVE-2026-2", isExploited: true);
        AddBuild("Orders", "0", component: ("Ink", "2.0"), tags: "env:test");

        var list = await GetListAsync("&byComponent=true");

        Assert.Empty(list.Items);
        Assert.Equal((3, 2), (list.Total, list.TotalComponents));
        Assert.Equal([("Quill", 2, 1, 1, 2), ("Ink", 1, 0, 0, 1)], list.Components!.Select(x => (x.Name, x.Vulnerabilities, x.Urgent, x.Exploited, x.Environments)));
        // The same filters count here
        Assert.Equal([("Quill", 1, 1)], (await GetListAsync("&byComponent=true&urgent=true&environment=test")).Components!.Select(x => (x.Name, x.Vulnerabilities, x.Environments)));
        var quill = await GetListAsync($"&component={Uri.EscapeDataString(Quill)}");
        Assert.Equal((2, 2, 0), (quill.Total, quill.Items.Count, quill.Decided));
        Assert.Equal(["Billing", "Orders"], quill.Builds.Select(x => x.Build.Name));
        Assert.Null(quill.Components);
    }

    [Fact]
    public async Task SeveralAreDecidedWithOneReason()
    {
        var build = AddBuild("Orders", "1", tags: "env:test");
        AddMore(build, "CVE-2026-2");
        AddMore(build, "CVE-2026-3");

        Assert.Equal(HttpStatusCode.NoContent, await SendSeveralAsync(_administrator, CreateSeveral(Number, "CVE-2026-2", Number) with { Kind = DecisionKind.RiskAccepted, EndsOn = Today.AddDays(30) }));

        var open = await GetListAsync("");
        Assert.Equal((1, 2), (open.Total, open.Decided));
        Assert.Equal("CVE-2026-3", Assert.Single(open.Items).Vulnerability);
        Assert.Equal("Never called", Assert.Single((await GetFindingAsync()).Decisions).Reason);
        var entries = (await _administrator.GetAsync<AuditPage>("GET", "api/audit")).Lines.Where(x => x.Action.StartsWith("Accepted the risk", StringComparison.Ordinal));
        Assert.Equal(2, entries.Count());
    }

    [Theory]
    [InlineData("attacked", HttpStatusCode.Conflict)]
    [InlineData("decided", HttpStatusCode.Conflict)]
    [InlineData("unknown", HttpStatusCode.NotFound)]
    [InlineData("other build", HttpStatusCode.BadRequest)]
    public async Task WhenOneCannotBeDecidedNoneIs(string problem, HttpStatusCode expected)
    {
        var build = AddBuild("Orders", "1", tags: "env:test");
        if (problem != "unknown")
        {
            AddMore(problem == "other build" ? AddBuild("Billing", "1") : build, "CVE-2026-2", isExploited: problem == "attacked");
        }

        if (problem == "decided")
        {
            Assert.Equal(HttpStatusCode.NoContent, await SendAsync(_administrator, Create(DecisionScope.Everywhere, null) with { Vulnerability = "CVE-2026-2" }));
        }

        var request = CreateSeveral(Number, "CVE-2026-2");
        Assert.Equal(expected, await SendSeveralAsync(_administrator, problem == "other build" ? request with { Scope = DecisionScope.Build, Build = FakeHub.GetId(build) } : request));

        Assert.Empty((await GetFindingAsync()).Decisions);
    }

    [Fact]
    public async Task WhatAttackersUsedBeforeNeedsADecisionOfItsOwn()
    {
        var build = AddBuild("Orders", "1", tags: "env:test");
        StartAttacks();
        await GetListAsync("");
        SetAttacks(false);
        AddMore(build, "CVE-2026-2");
        ReadAgain();

        // Nobody says it now, and nobody decided about it
        Assert.Equal([(Number, false, true), ("CVE-2026-2", false, false)], (await GetListAsync("")).Items.Select(x => (x.Vulnerability, x.IsExploited, x.WasExploited)));
        Assert.Equal(HttpStatusCode.Conflict, await SendSeveralAsync(_administrator, CreateSeveral("CVE-2026-2", Number)));
        Assert.Equal(2, (await GetListAsync("")).Total);
        await DecideAsync(DecisionScope.Everywhere, null);
        Assert.Equal(1, (await GetListAsync("")).Total);
    }

    [Fact]
    public async Task AProductCanBeChosenByABuildThatDoesNotHaveAllOfThem()
    {
        var first = AddBuild("Orders", "1", tags: "env:test");
        AddMore(AddBuild("Orders", "2"), "CVE-2026-2");
        var list = await GetListAsync($"&component={Uri.EscapeDataString(Quill)}");
        Assert.Equal([("1", "CVE-2026-2"), ("2", "")], list.Builds.Select(x => (x.Build.Version, string.Join(", ", x.Without))));

        Assert.Equal(HttpStatusCode.NoContent, await SendSeveralAsync(_administrator, CreateSeveral("CVE-2026-2") with { Scope = DecisionScope.Product, Build = FakeHub.GetId(first) }));

        Assert.Equal(Number, Assert.Single((await GetListAsync("")).Items).Vulnerability);
    }

    [Fact]
    public async Task OnlyEditorsDecideAboutSeveralAndNotAboutNothing()
    {
        AddBuild("Orders", "1", tags: "env:test");
        var (viewer, _, _) = await _host.AddAsync(_administrator, "vera", Role.Viewer);

        Assert.Equal(HttpStatusCode.Forbidden, await SendSeveralAsync(viewer, CreateSeveral(Number)));
        Assert.Equal(HttpStatusCode.BadRequest, await SendSeveralAsync(_administrator, CreateSeveral()));
        Assert.Equal(HttpStatusCode.BadRequest, await SendSeveralAsync(_administrator, CreateSeveral() with { Vulnerabilities = null }));
        Assert.Equal(HttpStatusCode.BadRequest, await SendSeveralAsync(_administrator, CreateSeveral(Number) with { Reason = " " }));
        Assert.Equal(HttpStatusCode.BadRequest, await SendSeveralAsync(_administrator, CreateSeveral([.. Enumerable.Range(0, 1001).Select(x => $"CVE-{x}")])));
        Assert.Equal(1, (await GetListAsync("")).Total);
    }

    [Fact]
    public async Task ANewLookIsCountedOnlyWhereItIsNeeded()
    {
        var used = AddBuild("Orders", "2", tags: "env:test");
        AddBuild("Orders", "1");
        await DecideAsync(DecisionScope.Everywhere, null);
        StartAttacks();
        await DecideAsync(DecisionScope.Build, used, isExploited: true);

        Assert.Equal(0, (await GetListAsync("&use=InUse&lookAgain=true")).Total);
        Assert.Equal(1, (await GetListAsync("&use=Other&lookAgain=true")).Total);
        Assert.Equal(0, (await _administrator.GetAsync<Answer<Overview>>("GET", "api/overview")).Content.NeedNewLookInUse);
    }

    [Theory]
    // The record of the first CVE number says it, and an advisory names both
    [InlineData("CVE-1:CVE-1,GHSA-a:true;GHSA-a:GHSA-a,CVE-1,CVE-2:false;CVE-2:CVE-2,GHSA-a:false", "CVE-1")]
    // Only the advisory says it, so it can be both
    [InlineData("CVE-1:CVE-1:false;GHSA-a:GHSA-a,CVE-1,CVE-2:true;CVE-2:CVE-2:false", "CVE-1,CVE-2")]
    // What has no CVE number can be either of them
    [InlineData("CVE-1:CVE-1,GHSA-a:true;CVE-2:CVE-2,GHSA-a:false;OSV-1:OSV-1,GHSA-a:false", "CVE-1,OSV-1")]
    [InlineData("OSV-1:OSV-1,GHSA-a:true;CVE-1:CVE-1,GHSA-a:false;CVE-2:CVE-2,GHSA-a:false", "CVE-1,CVE-2,OSV-1")]
    [InlineData("GHSA-a:GHSA-a:true;OSV-1:OSV-1,ghsa-a,GHSA-b:false;CVE-1:CVE-1,GHSA-b:false", "CVE-1,GHSA-a,OSV-1")]
    [InlineData("CVE-1:CVE-1,CVE-2:true;CVE-2:CVE-2:false", "CVE-1")]
    // The advisory only repeats what the record of the first one says
    [InlineData("CVE-1:CVE-1:true;GHSA-a:GHSA-a,CVE-1,CVE-2:true;CVE-2:CVE-2:false", "CVE-1")]
    // No chain leads from one CVE number to another, but what has none can be each one that it is linked to
    [InlineData("OSV-1:OSV-1,GHSA-a,CVE-1:true;GHSA-a:GHSA-a,CVE-1,CVE-2:false", "CVE-1")]
    [InlineData("CVE-1:CVE-1,GHSA-c:true;OSV-1:OSV-1,GHSA-c,GHSA-a:false;GHSA-a:GHSA-a,CVE-1,CVE-2:false", "CVE-1,OSV-1")]
    [InlineData("CVE-1:CVE-1,GHSA-a:true;OSV-1:OSV-1,GHSA-a:false;CVE-2:CVE-2,OSV-1:false", "CVE-1,OSV-1")]
    [InlineData("GHSA-a:GHSA-a:true;CVE-1:CVE-1,GHSA-a,GHSA-b:false;CVE-2:CVE-2,GHSA-b:false", "CVE-1,CVE-2,GHSA-a")]
    [InlineData("OSV-1:OSV-1:true;GHSA-a:GHSA-a,OSV-1,CVE-1:false;CVE-2:CVE-2,GHSA-a:false", "CVE-1,CVE-2,OSV-1")]
    public void AttacksOnOneCveNumberSayNothingAboutAnother(string records, string expected)
    {
        List<Finding> findings =
        [
            .. from record in records.Split(';')
               let parts = record.Split(':')
               let names = parts[1].Split(',')
               from id in Vulnerability.ChooseIds(names)
               select new Finding { Project = Guid.Empty, Component = new ComponentName { Name = "Quill", Version = "1.0" }, Vulnerability = new Vulnerability { Id = id, Name = parts[0], Names = names, Source = "x", IsExploited = bool.Parse(parts[2]) } },
        ];

        var attacked = Reading.LinkedNumbers.Find(findings, x => x.IsExploited == true);

        Assert.Equal(expected.Split(','), findings.Select(x => x.Vulnerability).Where(attacked.Include).Select(x => x.Id).Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ARecordWithTwoCveNumbersIsOpenUntilBothAreDecided()
    {
        const string Advisory = "GHSA-aaaa-bbbb-cccc";
        var orders = _host.Hub.AddBuild("APPLICATION", "Orders", "1", tags: "env:test");
        // Each entry of the other names is a pair
        var finding = _host.Hub.AddFinding(orders, _host.Hub.AddComponent(orders, "Quill", "1.0", Quill), Advisory, source: "GITHUB", alias: new JsonObject { ["cveId"] = "CVE-2026-2", ["ghsaId"] = Advisory });
        finding["vulnerability"]!["aliases"]!.AsArray().Add(new JsonObject { ["cveId"] = Number, ["ghsaId"] = Advisory });
        Assert.Equal([Number, "CVE-2026-2"], (await GetListAsync("")).Items.Select(x => x.Vulnerability));

        var detail = await GetFindingAsync();
        Assert.Equal([Advisory], detail.OtherNames);
        Assert.Equal(["CVE-2026-2"], detail.OtherVulnerabilities);

        await DecideAsync(DecisionScope.Everywhere, null);
        Assert.Equal(["CVE-2026-2"], (await GetListAsync("")).Items.Select(x => x.Vulnerability));

        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(_administrator, Create(DecisionScope.Everywhere, null) with { Vulnerability = "CVE-2026-2" }));
        Assert.Empty((await GetListAsync("")).Items);
    }

    [Theory]
    [InlineData("GHSA-a,CVE-2026-2,CVE-2026-1", "CVE-2026-1,CVE-2026-2")]
    [InlineData("GHSA-a,CVE-2026-1", "CVE-2026-1")]
    [InlineData("GHSA-a,OSV-1", "GHSA-a")]
    [InlineData("CVE-2026-2,CVE-2026-1", "CVE-2026-2")]
    public void ARecordIsAnEntryForEachCveNumberUnlessItIsAboutOne(string names, string expected) => Assert.Equal(expected.Split(','), Vulnerability.ChooseIds(names.Split(',')));

    [Fact]
    public async Task AnUndoneDecisionStaysReadable()
    {
        AddBuild("Orders", "1");
        await DecideAsync(DecisionScope.Everywhere, null);
        var id = Assert.Single((await GetFindingAsync()).Decisions).Id;

        Assert.Equal(HttpStatusCode.Conflict, await SendAsync(_administrator, Create(DecisionScope.Everywhere, null)));
        Assert.Equal(HttpStatusCode.NoContent, (await _administrator.SendAsync("DELETE", $"api/decisions/{id}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await _administrator.SendAsync("DELETE", $"api/decisions/{id}")).Status);

        Assert.Equal(["Orders 1"], await GetOpenAsync());
        var decision = Assert.Single((await GetFindingAsync()).Decisions);
        Assert.Equal((DecisionState.Undone, "admin"), (decision.State, decision.UndoneBy));
        await DecideAsync(DecisionScope.Everywhere, null);
        Assert.Equal([DecisionState.Active, DecisionState.Undone], (await GetFindingAsync()).Decisions.Select(x => x.State));

        var lines = (await _administrator.GetAsync<AuditPage>("GET", "api/audit")).Lines.Reverse().Select(x => $"{x.Actor}: {x.Action}: {x.Subject}").Where(x => x.Contains(Number, StringComparison.Ordinal));
        Assert.Equal(
            [
                "admin: Decided that a vulnerability does not affect: CVE-2026-1 in Quill 1.0, everywhere",
                "admin: Undid a decision: CVE-2026-1 in pkg:nuget/Quill@1.0, everywhere",
                "admin: Decided that a vulnerability does not affect: CVE-2026-1 in Quill 1.0, everywhere",
            ],
            lines);
    }

    [Fact]
    public async Task OnlyEditorsAndAdministratorsDecide()
    {
        AddBuild("Orders", "1");
        var (viewer, _, _) = await _host.AddAsync(_administrator, "vera", Role.Viewer);
        var (editor, _, _) = await _host.AddAsync(_administrator, "eddie", Role.Editor);

        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(viewer, Create(DecisionScope.Everywhere, null)));
        foreach (var purpose in Enum.GetValues<KeyPurpose>())
        {
            var program = _host.CreateVisitor();
            program.Key = (await _administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest($"{purpose}", purpose, Today.AddDays(30)))).Key;
            Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(program, Create(DecisionScope.Everywhere, null)));
        }

        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(editor, Create(DecisionScope.Everywhere, null)));
        var id = Assert.Single((await GetFindingAsync()).Decisions).Id;
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.SendAsync("DELETE", $"api/decisions/{id}")).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await editor.SendAsync("DELETE", $"api/decisions/{id}")).Status);
    }

    [Fact]
    public async Task ADecisionThatIsNotClearIsRefused()
    {
        AddBuild("Orders", "1");
        var other = _host.Hub.AddBuild("APPLICATION", "Billing", "1");
        var good = Create(DecisionScope.Everywhere, null);
        var risk = good with { Kind = DecisionKind.RiskAccepted };
        DecisionRequest[] wrong =
        [
            good with { Reason = " " },
            good with { Reason = null },
            good with { Reason = new string('x', Decision.MaximumReason + 1) },
            good with { Reason = "a\0b" },
            good with { EndsOn = Today.AddDays(-1) },
            good with { Kind = (DecisionKind)7 },
            good with { Scope = (DecisionScope)7 },
            good with { Scope = DecisionScope.Build },
            good with { Scope = DecisionScope.Product, Build = FakeHub.GetId(other) },
            risk,
            risk with { EndsOn = Today.AddYears(1).AddDays(1) },
        ];

        foreach (var request in wrong)
        {
            Assert.True(await SendAsync(_administrator, request) == HttpStatusCode.BadRequest, request.ToString());
        }

        Assert.Equal(HttpStatusCode.NotFound, await SendAsync(_administrator, good with { Component = "pkg:nuget/Quill@9" }));
        Assert.Equal(HttpStatusCode.NotFound, await SendAsync(_administrator, good with { Vulnerability = null }));
        Assert.Equal(0L, await _host.Database.ReadAsync<long>("SELECT count(*) FROM decisions"));
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(_administrator, risk with { EndsOn = Today.AddYears(1) }));
    }

    [Fact]
    public async Task WhatIsInABuildStaysVisible()
    {
        var old = AddBuild("Orders", "1", tags: "env:test");
        var current = AddBuild("Orders", "2", isLatest: true);
        await DecideAsync(DecisionScope.Build, current);

        var build = (await _administrator.GetAsync<Answer<BuildDetail>>("GET", $"api/builds/{FakeHub.GetId(current)}")).Content;
        var row = Assert.Single(build.Components);
        Assert.Equal((CheckResult.Decided, 0, 1), (row.Result, row.Findings.Count, row.Decided.Count));
        Assert.Null(row.Rating);
        Assert.Empty(build.Comparison!.Fixed!);

        var search = (await _administrator.GetAsync<Answer<SearchResult>>("GET", "api/search?q=quill")).Content;
        Assert.Equal([Number], Assert.Single(Assert.Single(search.Components).Versions).Vulnerabilities);
        Assert.True(Assert.Single((await GetFindingAsync()).NewestBuilds).IsAffected);
        Assert.Equal(NewestState.Affected, Assert.Single((await GetListAsync("")).Items).Newest);

        var product = Assert.Single((await _administrator.GetAsync<Answer<ProductList>>("GET", "api/products")).Content.Applications);
        Assert.Equal((1, 0), (product.FindingsInUse, product.FindingsInNewest));
        Assert.NotNull(old);
    }

    private static string FindingAddress => $"api/vulnerability?vulnerability={Number}&component={Uri.EscapeDataString(Quill)}";

    private static DecisionRequest Create(DecisionScope scope, JsonObject? build) =>
        new(Number, Quill, DecisionKind.NotAffected, scope, build == null ? null : FakeHub.GetId(build), " Never called ", null);

    private void AddMore(JsonObject build, string number, bool isExploited = false) =>
        _host.Hub.AddFinding(build, _host.Hub.Server.Components[FakeHub.GetId(build)].FirstOrDefault(x => x["purl"]!.GetValue<string>() == Quill) ?? _host.Hub.AddComponent(build, "Quill", "1.0", Quill), number, isExploited: isExploited);

    private static SeveralDecisionsRequest CreateSeveral(params string[] numbers) => new(numbers, Quill, DecisionKind.NotAffected, DecisionScope.Everywhere, null, "Never called", null);

    private static async Task<HttpStatusCode> SendSeveralAsync(Visitor visitor, SeveralDecisionsRequest request) => (await visitor.SendAsync("POST", "api/decisions/several", request)).Status;

    private static async Task<HttpStatusCode> SendAsync(Visitor visitor, DecisionRequest request) => (await visitor.SendAsync("POST", "api/decisions", request)).Status;

    private async Task DecideAsync(DecisionScope scope, JsonObject? build, DecisionKind kind = DecisionKind.NotAffected, DateOnly? endsOn = null, bool isExploited = false)
    {
        var (status, body) = await _administrator.SendAsync("POST", "api/decisions", Create(scope, build) with { Kind = kind, EndsOn = endsOn, IsExploited = isExploited });
        Assert.True(status == HttpStatusCode.NoContent, $"{status} {body}");
    }

    private JsonObject AddBuild(string name, string version, string classifier = "APPLICATION", (string Name, string Version)? component = null, bool isLatest = false, params string[] tags)
    {
        var build = _host.Hub.AddBuild(classifier, name, version, latest: isLatest, tags: tags);
        var (library, number) = component ?? ("Quill", "1.0");
        _host.Hub.AddFinding(build, _host.Hub.AddComponent(build, library, number, $"pkg:nuget/{library}@{number}"), Number);
        return build;
    }

    private void StartAttacks() => SetAttacks(true);

    private void SetAttacks(bool isExploited)
    {
        foreach (var finding in _host.Hub.Findings)
        {
            finding["vulnerability"]!["isKev"] = isExploited;
        }

        ReadAgain();
    }

    private void ReadAgain() => _host.Time.Now += Reading.HubReader.Lifetime + TimeSpan.FromSeconds(1);

    private async Task<FindingList> GetListAsync(string filter, Visitor? visitor = null) => (await (visitor ?? _administrator).GetAsync<Answer<FindingList>>("GET", $"api/vulnerabilities?take=100{filter}")).Content;

    private async Task<FindingDetail> GetFindingAsync() => (await _administrator.GetAsync<Answer<FindingDetail>>("GET", FindingAddress)).Content;

    private async Task<IEnumerable<string>> GetOpenAsync() =>
        (await GetFindingAsync()).Builds.Where(x => !x.IsDecided).Select(x => $"{x.Build.Name} {x.Build.Version}").Order(StringComparer.Ordinal);
}
