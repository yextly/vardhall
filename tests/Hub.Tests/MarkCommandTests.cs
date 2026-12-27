using System.Net;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Tests;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>"vardhall mark" through the hub and the plugin, up to a fake Dependency-Track.</summary>
public sealed class MarkCommandTests : IAsyncLifetime
{
    private const string Test = "cluster-a/quillfern/test";

    private readonly TemporaryFolder _folder = new();
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();
    private CommandHost _host = null!;

    public MarkCommandTests()
    {
        Write("cluster-a.json", "cluster-a", null, (EnvironmentFile.Ingress, "3.0"));
        Write("cluster-a/quillfern/test.json", Test, "cluster-a", (EnvironmentFile.Shop, "2.0"));
    }

    private FakeDependencyTrack Server => _host.Hub.Server;

    public async ValueTask InitializeAsync()
    {
        _host = await CommandHost.StartAsync();
        _host.Time.Now = EnvironmentFile.Now;
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        _output.Dispose();
        _error.Dispose();
        _folder.Dispose();
    }

    [Fact]
    public async Task TheHubShowsWhatIsInUse()
    {
        var old = Server.Add(EnvironmentFile.Shop, "1.0", tags: ["env:" + Test, "Team:Blue"]);
        var used = Server.Add(EnvironmentFile.Shop, "2.0", active: false, tags: "bundle:7");
        var newest = Server.Add(EnvironmentFile.Shop, "3.0", latest: true);
        var ingress = Server.Add(EnvironmentFile.Ingress, "3.0", latest: true);

        Assert.Equal(MarkCommand.Done, await RunAsync());

        Assert.False(old["active"]!.GetValue<bool>());
        Assert.Equal(["Team:Blue"], FakeDependencyTrack.GetTags(old));
        Assert.True(used["active"]!.GetValue<bool>());
        Assert.Equal(["bundle:7", "env:" + Test], FakeDependencyTrack.GetTags(used));
        Assert.True(newest["active"]!.GetValue<bool>());
        Assert.True(ingress["isLatest"]!.GetValue<bool>());
        Assert.Equal(["env:cluster-a", "env:" + Test], FakeDependencyTrack.GetTags(ingress).Order());
    }

    [Fact]
    public async Task AnUnusedFixStaysCheckedUntilSomebodyMarksItForPruning()
    {
        Server.Add(EnvironmentFile.Shop, "2.0", latest: true);
        var original = Server.Add(EnvironmentFile.Shop, "1.4.0", tags: "line:1.4");
        var correction = Server.Add(EnvironmentFile.Shop, "1.4.1", tags: "line:1.4");
        original["lastBomImport"] = EnvironmentFile.Now.AddDays(-9).ToUnixTimeMilliseconds();
        correction["lastBomImport"] = EnvironmentFile.Now.AddDays(-1).ToUnixTimeMilliseconds();

        Assert.Equal(MarkCommand.Done, await RunAsync());
        Assert.False(original["active"]!.GetValue<bool>());
        Assert.True(correction["active"]!.GetValue<bool>());

        correction["tags"]!.AsArray().Add((System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject { ["name"] = "prune" });

        Assert.Equal(MarkCommand.Done, await RunAsync());
        Assert.False(original["active"]!.GetValue<bool>());
        Assert.False(correction["active"]!.GetValue<bool>());
        Assert.Equal(["line:1.4", "prune"], FakeDependencyTrack.GetTags(correction));
    }

    [Fact]
    public async Task TheLatestBuildMarkedForPruningBecomesInactive()
    {
        Server.Add(EnvironmentFile.Shop, "2.0");
        var project = Server.Add("registry.example.com/web/old", "1.0", latest: true, tags: "prune");

        Assert.Equal(MarkCommand.Done, await RunAsync());

        Assert.False(project["active"]!.GetValue<bool>());
        Assert.True(project["isLatest"]!.GetValue<bool>());
    }

    [Fact]
    public async Task AnApplicationFollowsTheContainerThatShipsIt()
    {
        Server.Add(EnvironmentFile.Shop, "2.0", tags: "env:" + Test);
        var used = AddApplication("shop-service", "5.0");
        var unused = AddApplication("shop-service", "4.0");
        var other = AddApplication("desktop-client", "1.0");
        var current = Server.AddBundle("suite", "7.1", (EnvironmentFile.Shop, "2.0", [("shop-service", "5.0"), ("shop-reports", "1.0")]));
        var old = Server.AddBundle("suite", "7.0", (EnvironmentFile.Shop, "1.0", [("shop-service", "4.0")]));

        Assert.Equal(MarkCommand.Done, await RunAsync());

        Assert.Equal(["env:" + Test], FakeDependencyTrack.GetTags(used));
        Assert.All(Server.Projects, x => Assert.True(x["active"]!.GetValue<bool>()));

        Assert.Equal(MarkCommand.Done, await RunAsync(deactivateApplications: true));

        Assert.Equal([true, false, true, true, false], new[] { used, unused, other, current, old }.Select(x => x["active"]!.GetValue<bool>()));
        Assert.Contains($"Not checked, no SBOM in the hub: shop-reports:1.0, in {EnvironmentFile.Shop}:2.0", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("1 containers and 1 applications not checked", _output.ToString(), StringComparison.Ordinal);

        Server.Requests.Clear();
        Assert.Equal(MarkCommand.Done, await RunAsync(deactivateApplications: true));
        Assert.All(Server.Requests, x => Assert.Equal(HttpMethod.Get, x.Method));
    }

    [Fact]
    public async Task WhatHoldsTheApplicationsBackNeedsAttentionOnlyWhenTheyWereAskedFor()
    {
        Server.Add(EnvironmentFile.Shop, "2.0");
        var unused = AddApplication("shop-service", "4.0");
        Server.AddBundle("suite", "7.0", (EnvironmentFile.Shop, "1.0", [("shop-service", "4.0")]));
        Server.Add("other-suite", "1.0").Remove("classifier");

        Assert.Equal(MarkCommand.Done, await RunAsync());
        Assert.Empty(_error.ToString());

        Assert.Equal(MarkCommand.DoneWithProblems, await RunAsync(deactivateApplications: true));
        Assert.True(unused["active"]!.GetValue<bool>());
        Assert.Contains($"No bundle says which applications {EnvironmentFile.Shop}:2.0 ships", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("No SBOM was ever imported for other-suite:1.0", _output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""[{ "uuid": "3e671687-395b-41f5-a30f-a58921a69b79" }]""")]
    [InlineData("[{}]")]
    [InlineData("{}")]
    [InlineData("<html>")]
    public async Task ABundleThatCannotBeReadStopsTheRun(string links)
    {
        var unused = Server.Add(EnvironmentFile.Shop, "1.0");
        var bundle = Server.AddBundle("suite", "7.0", (EnvironmentFile.Shop, "2.0", [("shop-service", "5.0")]));
        Server.Components[Guid.Parse(bundle["uuid"]!.GetValue<string>())].Single(x => x["classifier"]!.GetValue<string>() == "CONTAINER")["directDependencies"] = links;

        Assert.Equal(MarkCommand.Failed, await RunAsync());

        Assert.True(unused["active"]!.GetValue<bool>());
        Assert.StartsWith("Nothing was changed.", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains(_host.Lines, x => x.Contains("The bundle suite:7.0", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ADryRunOnlyReads()
    {
        Server.Add(EnvironmentFile.Shop, "2.0");

        Assert.Equal(MarkCommand.Done, await RunAsync(dryRun: true));

        Assert.All(Server.Requests, x => Assert.Equal(HttpMethod.Get, x.Method));
        Assert.Contains("1 builds would change", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains($"no SBOM in the hub: {EnvironmentFile.Ingress}:3.0", _output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    public async Task OneBadFileStopsTheRunBeforeTheHubIsUsed(string content)
    {
        _folder.Write("bad.json", content);

        Assert.Equal(MarkCommand.Failed, await RunAsync());

        Assert.Empty(Server.Requests);
        Assert.Contains("Nothing was changed. bad.json", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TwoFilesForTheSameEnvironmentAreRejected()
    {
        Write("copy.json", Test.ToUpperInvariant(), "cluster-a");

        Assert.Equal(MarkCommand.Failed, await RunAsync());
        Assert.Empty(Server.Requests);
    }

    [Fact]
    public async Task AFolderWithoutFilesIsRejected()
    {
        using var empty = new TemporaryFolder();

        Assert.Equal(MarkCommand.Failed, await RunAsync(folder: empty.Directory.FullName));
        Assert.Equal(MarkCommand.Failed, await RunAsync(folder: empty.GetPath("missing")));
        Assert.Empty(Server.Requests);
    }

    [Fact]
    public async Task AMissingEnvironmentIsReportedAndKept()
    {
        var project = Server.Add(EnvironmentFile.Shop, "1.0", tags: "env:cluster-a/quillfern/prod");

        Assert.Equal(MarkCommand.DoneWithProblems, await RunAsync());

        Assert.True(project["active"]!.GetValue<bool>());
        Assert.Contains("cluster-a/quillfern/prod", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AllPagesAreRead()
    {
        for (var i = 0; i < 250; i++)
        {
            Server.Add($"registry.example.com/other/{i}", "1.0", latest: true);
        }

        var used = Server.Add(EnvironmentFile.Shop, "2.0", active: false);

        Assert.Equal(MarkCommand.Done, await RunAsync());

        Assert.True(used["active"]!.GetValue<bool>());
        Assert.Equal(3, Server.Requests.Count(x => x.RequestUri!.AbsolutePath == "/api/v1/project"));
    }

    [Fact]
    public async Task AnIncompleteListOfBuildsStopsTheRun()
    {
        Server.Add(EnvironmentFile.Shop, "1.0");
        Server.Override = _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
            response.Headers.Add("X-Total-Count", "1");
            return response;
        };

        Assert.Equal(MarkCommand.Failed, await RunAsync());
        // Read again, and nothing is changed
        Assert.Equal(3, Server.Requests.Count);
        Assert.All(Server.Requests, x => Assert.Equal(HttpMethod.Get, x.Method));
    }

    [Fact]
    public async Task ATagAddedDuringTheRunIsKept()
    {
        var project = Server.Add(EnvironmentFile.Shop, "2.0");
        Server.Override = request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith(project["uuid"]!.GetValue<string>(), StringComparison.Ordinal) && (request.Method == HttpMethod.Get))
            {
                project["tags"]!.AsArray().Add((System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject { ["name"] = "reviewed" });
                project["isLatest"] = true;
            }

            return null;
        };

        Assert.Equal(MarkCommand.Done, await RunAsync());

        Assert.Equal(["reviewed", "env:" + Test], FakeDependencyTrack.GetTags(project));
        Assert.True(project["isLatest"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "PORTFOLIO_MANAGEMENT_UPDATE")]
    [InlineData(HttpStatusCode.InternalServerError, "error 500")]
    public async Task AFailureHalfwayComesAfterTheBuildsInUse(HttpStatusCode status, string reason)
    {
        var unused = Server.Add(EnvironmentFile.Shop, "1.0");
        var used = Server.Add(EnvironmentFile.Shop, "2.0", active: false);
        Server.Override = x => (x.Method == HttpMethod.Patch) && (Server.Requests.Count(r => r.Method == HttpMethod.Patch) > 1) ? new HttpResponseMessage(status) : null;

        Assert.Equal(MarkCommand.Failed, await RunAsync());

        Assert.True(used["active"]!.GetValue<bool>());
        Assert.True(unused["active"]!.GetValue<bool>());
        Assert.Contains(reason, _error.ToString(), StringComparison.Ordinal);
        Assert.Contains("1 of 2 builds changed", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABuildThatIsRefusedDoesNotStopTheOthers()
    {
        // Dependency-Track refuses to make a project inactive while it has active children
        var parent = Server.Add(EnvironmentFile.Shop, "1.0");
        var unused = Server.Add(EnvironmentFile.Shop, "1.1");
        Server.Add(EnvironmentFile.Shop, "2.0");
        Server.Override = x => Refuse(x, parent, HttpStatusCode.Conflict);

        Assert.Equal(MarkCommand.Failed, await RunAsync());

        Assert.True(parent["active"]!.GetValue<bool>());
        Assert.False(unused["active"]!.GetValue<bool>());
    }

    [Fact]
    public async Task NoBuildBecomesInactiveWhenOneInUseIsRefused()
    {
        var unused = Server.Add(EnvironmentFile.Shop, "1.0");
        var refused = Server.Add(EnvironmentFile.Ingress, "3.0", active: false);
        var used = Server.Add(EnvironmentFile.Shop, "2.0", active: false);
        Server.Override = x => Refuse(x, refused, HttpStatusCode.NotFound);

        Assert.Equal(MarkCommand.Failed, await RunAsync());

        Assert.True(used["active"]!.GetValue<bool>());
        Assert.True(unused["active"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("<html>")]
    [InlineData("{}")]
    [InlineData("""[{ "uuid": "x" }]""")]
    [InlineData("""[{ "uuid": "3e671687-395b-41f5-a30f-a58921a69b79", "name": "a", "active": true }]""")]
    public async Task AnUnexpectedAnswerIsAnErrorAndNotACrash(string content)
    {
        Server.Override = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) };

        Assert.Equal(MarkCommand.Failed, await RunAsync());
    }

    [Fact]
    public async Task AnUnreachableDependencyTrackIsAnErrorAndNotACrash()
    {
        Server.Override = _ => throw new HttpRequestException("no such host");

        Assert.Equal(MarkCommand.Failed, await RunAsync());
        Assert.Contains("Nothing was changed. Dependency-Track cannot be reached.", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheKeyIsSentAndNeverShown()
    {
        Server.Override = _ => new HttpResponseMessage(HttpStatusCode.Unauthorized);

        await RunAsync();

        Assert.Equal([SourcePlugin.SourceKey], Server.Requests[0].Headers.GetValues("X-Api-Key"));
        Assert.DoesNotContain(SourcePlugin.SourceKey, _output.ToString() + _error, StringComparison.Ordinal);
        Assert.DoesNotContain("internal.example.com", _output.ToString() + _error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--hub", "https://hub.example.com")]
    [InlineData("--hub", "hub.example.com")]
    public async Task TheCommandLineIsUnderstoodAndNothingRunsWithoutAKeyOrAProperAddress(params string[] hub)
    {
        Assert.True(string.IsNullOrEmpty(Environment.GetEnvironmentVariable(VardhallConnection.KeyVariable)));
        var result = MarkCommand.Create().Parse(["--environments", _folder.Directory.FullName, .. hub, "--remove", "a", "--remove", "b", "--max-age-days", "3", "--deactivate-applications", "--dry-run"]);

        Assert.Empty(result.Errors);
        Assert.Equal(MarkCommand.Failed, await result.InvokeAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("366")]
    [InlineData("two")]
    public void AnImpossibleAgeIsRejected(string days)
    {
        Assert.NotEmpty(MarkCommand.Create().Parse(["--environments", ".", "--hub", "https://hub.example.com", "--max-age-days", days]).Errors);
    }

    private System.Text.Json.Nodes.JsonObject AddApplication(string name, string version)
    {
        var project = Server.Add(name, version);
        project["classifier"] = "APPLICATION";
        project["lastBomImport"] = 1;
        return project;
    }

    private static HttpResponseMessage? Refuse(HttpRequestMessage request, System.Text.Json.Nodes.JsonObject project, HttpStatusCode status) =>
        (request.Method == HttpMethod.Patch) && request.RequestUri!.AbsolutePath.EndsWith(project["uuid"]!.GetValue<string>(), StringComparison.Ordinal)
            ? new HttpResponseMessage(status)
            : null;

    private Task<int> RunAsync(bool dryRun = false, string? folder = null, bool deactivateApplications = false) => MarkCommand.RunAsync(
        _host.CreateClient(),
        new DirectoryInfo(folder ?? _folder.Directory.FullName), [], 2, deactivateApplications, dryRun, _output, _error, TestContext.Current.CancellationToken);

    private void Write(string path, string name, string? cluster, params (string Name, string Version)[] containers) =>
        _folder.Write(path, EnvironmentFile.Create(name, cluster, containers).ToBytes());
}
