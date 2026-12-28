using System.Net;
using System.Text.Json.Nodes;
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
    [InlineData("CVE-2026-2", "CVE-2026-1", "CVE-2026-1,CVE-2026-2", false)]
    [InlineData("GHSA-b", "CVE-2026-1", "CVE-2026-1,GHSA-a", false)]
    public void TwoCveNumbersAreNeverTheSameProblem(string decided, string id, string names, bool isSame)
    {
        var decision = new Decision { Id = Guid.NewGuid(), Vulnerability = decided, Component = Quill, Kind = DecisionKind.NotAffected, Scope = DecisionScope.Everywhere, Reason = "x", MadeBy = "x", MadeAt = default };
        var finding = new Finding
        {
            Project = Guid.NewGuid(),
            Component = new ComponentName { Name = "Quill", Version = "1.0", Purl = Quill },
            Vulnerability = new Vulnerability { Id = id, Name = id, Names = names.Split(','), Source = "NVD" },
        };

        Assert.Equal(isSame, DecisionRules.IsAbout(decision, finding));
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

    private static async Task<HttpStatusCode> SendAsync(Visitor visitor, DecisionRequest request) => (await visitor.SendAsync("POST", "api/decisions", request)).Status;

    private async Task DecideAsync(DecisionScope scope, JsonObject? build, DecisionKind kind = DecisionKind.NotAffected, DateOnly? endsOn = null)
    {
        var (status, body) = await _administrator.SendAsync("POST", "api/decisions", Create(scope, build) with { Kind = kind, EndsOn = endsOn });
        Assert.True(status == HttpStatusCode.NoContent, $"{status} {body}");
    }

    private JsonObject AddBuild(string name, string version, string classifier = "APPLICATION", (string Name, string Version)? component = null, bool isLatest = false, params string[] tags)
    {
        var build = _host.Hub.AddBuild(classifier, name, version, latest: isLatest, tags: tags);
        var (library, number) = component ?? ("Quill", "1.0");
        _host.Hub.AddFinding(build, _host.Hub.AddComponent(build, library, number, $"pkg:nuget/{library}@{number}"), Number);
        return build;
    }

    private void ReadAgain() => _host.Time.Now += Reading.HubReader.Lifetime + TimeSpan.FromSeconds(1);

    private async Task<FindingList> GetListAsync(string filter, Visitor? visitor = null) => (await (visitor ?? _administrator).GetAsync<Answer<FindingList>>("GET", $"api/vulnerabilities?take=100{filter}")).Content;

    private async Task<FindingDetail> GetFindingAsync() => (await _administrator.GetAsync<Answer<FindingDetail>>("GET", FindingAddress)).Content;

    private async Task<IEnumerable<string>> GetOpenAsync() =>
        (await GetFindingAsync()).Builds.Where(x => !x.IsDecided).Select(x => $"{x.Build.Name} {x.Build.Version}").Order(StringComparer.Ordinal);
}
