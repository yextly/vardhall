using System.Net;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;

namespace Yextly.Vardhall.Collector.Tests;

public sealed class MarkCommandTests : IDisposable
{
    private const string Test = "cluster-a/quillfern/test";

    private readonly TemporaryFolder _folder = new();
    private readonly FakeDependencyTrack _server = new();
    private readonly HttpClient _client;
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    public MarkCommandTests()
    {
        _client = new HttpClient(_server, disposeHandler: false);
        Write("cluster-a.json", "cluster-a", null, (EnvironmentFile.Ingress, "3.0"));
        Write("cluster-a/quillfern/test.json", Test, "cluster-a", (EnvironmentFile.Shop, "2.0"));
    }

    public void Dispose()
    {
        _client.Dispose();
        _server.Dispose();
        _output.Dispose();
        _error.Dispose();
        _folder.Dispose();
    }

    [Fact]
    public async Task TheHubShowsWhatIsInUse()
    {
        var old = _server.Add(EnvironmentFile.Shop, "1.0", tags: ["env:" + Test, "Team:Blue"]);
        var used = _server.Add(EnvironmentFile.Shop, "2.0", active: false, tags: "bundle:7");
        var newest = _server.Add(EnvironmentFile.Shop, "3.0", latest: true);
        var ingress = _server.Add(EnvironmentFile.Ingress, "3.0", latest: true);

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
        _server.Add(EnvironmentFile.Shop, "2.0", latest: true);
        var original = _server.Add(EnvironmentFile.Shop, "1.4.0", tags: "line:1.4");
        var correction = _server.Add(EnvironmentFile.Shop, "1.4.1", tags: "line:1.4");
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
        _server.Add(EnvironmentFile.Shop, "2.0");
        var project = _server.Add("registry.example.com/web/old", "1.0", latest: true, tags: "prune");

        Assert.Equal(MarkCommand.Done, await RunAsync());

        Assert.False(project["active"]!.GetValue<bool>());
        Assert.True(project["isLatest"]!.GetValue<bool>());
    }

    [Fact]
    public async Task AnApplicationFollowsTheContainerThatShipsIt()
    {
        _server.Add(EnvironmentFile.Shop, "2.0", tags: "env:" + Test);
        var used = AddApplication("shop-service", "5.0");
        var unused = AddApplication("shop-service", "4.0");
        var other = AddApplication("desktop-client", "1.0");
        var current = _server.AddBundle("suite", "7.1", (EnvironmentFile.Shop, "2.0", [("shop-service", "5.0"), ("shop-reports", "1.0")]));
        var old = _server.AddBundle("suite", "7.0", (EnvironmentFile.Shop, "1.0", [("shop-service", "4.0")]));

        Assert.Equal(MarkCommand.Done, await RunAsync());

        Assert.Equal(["env:" + Test], FakeDependencyTrack.GetTags(used));
        Assert.All(_server.Projects, x => Assert.True(x["active"]!.GetValue<bool>()));

        Assert.Equal(MarkCommand.Done, await RunAsync(deactivateApplications: true));

        Assert.Equal([true, false, true, true, false], new[] { used, unused, other, current, old }.Select(x => x["active"]!.GetValue<bool>()));
        Assert.Contains($"Not checked, no SBOM in the hub: shop-reports:1.0, in {EnvironmentFile.Shop}:2.0", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("1 containers and 1 applications not checked", _output.ToString(), StringComparison.Ordinal);

        _server.Requests.Clear();
        Assert.Equal(MarkCommand.Done, await RunAsync(deactivateApplications: true));
        Assert.All(_server.Requests, x => Assert.Equal(HttpMethod.Get, x.Method));
    }

    [Fact]
    public async Task WhatHoldsTheApplicationsBackNeedsAttentionOnlyWhenTheyWereAskedFor()
    {
        _server.Add(EnvironmentFile.Shop, "2.0");
        var unused = AddApplication("shop-service", "4.0");
        _server.AddBundle("suite", "7.0", (EnvironmentFile.Shop, "1.0", [("shop-service", "4.0")]));
        _server.Add("other-suite", "1.0").Remove("classifier");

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
        var unused = _server.Add(EnvironmentFile.Shop, "1.0");
        var bundle = _server.AddBundle("suite", "7.0", (EnvironmentFile.Shop, "2.0", [("shop-service", "5.0")]));
        _server.Components[Guid.Parse(bundle["uuid"]!.GetValue<string>())].Single(x => x["classifier"]!.GetValue<string>() == "CONTAINER")["directDependencies"] = links;

        Assert.Equal(MarkCommand.Failed, await RunAsync());

        Assert.True(unused["active"]!.GetValue<bool>());
        Assert.Contains("Nothing was changed. The bundle suite:7.0", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADryRunOnlyReads()
    {
        _server.Add(EnvironmentFile.Shop, "2.0");

        Assert.Equal(MarkCommand.Done, await RunAsync(dryRun: true));

        Assert.All(_server.Requests, x => Assert.Equal(HttpMethod.Get, x.Method));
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

        Assert.Empty(_server.Requests);
        Assert.Contains("Nothing was changed. bad.json", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TwoFilesForTheSameEnvironmentAreRejected()
    {
        Write("copy.json", Test.ToUpperInvariant(), "cluster-a");

        Assert.Equal(MarkCommand.Failed, await RunAsync());
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task AFolderWithoutFilesIsRejected()
    {
        using var empty = new TemporaryFolder();

        Assert.Equal(MarkCommand.Failed, await RunAsync(folder: empty.Directory.FullName));
        Assert.Equal(MarkCommand.Failed, await RunAsync(folder: empty.GetPath("missing")));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task AMissingEnvironmentIsReportedAndKept()
    {
        var project = _server.Add(EnvironmentFile.Shop, "1.0", tags: "env:cluster-a/quillfern/prod");

        Assert.Equal(MarkCommand.DoneWithProblems, await RunAsync());

        Assert.True(project["active"]!.GetValue<bool>());
        Assert.Contains("cluster-a/quillfern/prod", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AllPagesAreRead()
    {
        for (var i = 0; i < 250; i++)
        {
            _server.Add($"registry.example.com/other/{i}", "1.0", latest: true);
        }

        var used = _server.Add(EnvironmentFile.Shop, "2.0", active: false);

        Assert.Equal(MarkCommand.Done, await RunAsync());

        Assert.True(used["active"]!.GetValue<bool>());
        Assert.Equal(3, _server.Requests.Count(x => x.RequestUri!.AbsolutePath == "/api/v1/project"));
    }

    [Fact]
    public async Task AnIncompleteListOfBuildsStopsTheRun()
    {
        _server.Add(EnvironmentFile.Shop, "1.0");
        _server.Override = _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
            response.Headers.Add("X-Total-Count", "1");
            return response;
        };

        Assert.Equal(MarkCommand.Failed, await RunAsync());
        Assert.Single(_server.Requests);
    }

    [Fact]
    public async Task ATagAddedDuringTheRunIsKept()
    {
        var project = _server.Add(EnvironmentFile.Shop, "2.0");
        _server.Override = request =>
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
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task AFailureHalfwayComesAfterTheBuildsInUse(HttpStatusCode status)
    {
        var unused = _server.Add(EnvironmentFile.Shop, "1.0");
        var used = _server.Add(EnvironmentFile.Shop, "2.0", active: false);
        _server.Override = x => (x.Method == HttpMethod.Patch) && (_server.Requests.Count(r => r.Method == HttpMethod.Patch) > 1) ? new HttpResponseMessage(status) : null;

        Assert.Equal(MarkCommand.Failed, await RunAsync());

        Assert.True(used["active"]!.GetValue<bool>());
        Assert.True(unused["active"]!.GetValue<bool>());
        Assert.Contains($"answered {(int)status}", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains("1 of 2 builds changed", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABuildThatIsRefusedDoesNotStopTheOthers()
    {
        // Dependency-Track refuses to make a project inactive while it has active children
        var parent = _server.Add(EnvironmentFile.Shop, "1.0");
        var unused = _server.Add(EnvironmentFile.Shop, "1.1");
        _server.Add(EnvironmentFile.Shop, "2.0");
        _server.Override = x => Refuse(x, parent, HttpStatusCode.Conflict);

        Assert.Equal(MarkCommand.Failed, await RunAsync());

        Assert.True(parent["active"]!.GetValue<bool>());
        Assert.False(unused["active"]!.GetValue<bool>());
    }

    [Fact]
    public async Task NoBuildBecomesInactiveWhenOneInUseIsRefused()
    {
        var unused = _server.Add(EnvironmentFile.Shop, "1.0");
        var refused = _server.Add(EnvironmentFile.Ingress, "3.0", active: false);
        var used = _server.Add(EnvironmentFile.Shop, "2.0", active: false);
        _server.Override = x => Refuse(x, refused, HttpStatusCode.NotFound);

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
        _server.Override = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) };

        Assert.Equal(MarkCommand.Failed, await RunAsync());
    }

    [Fact]
    public async Task AnUnreachableHubIsAnErrorAndNotACrash()
    {
        _server.Override = _ => throw new HttpRequestException("no such host");

        Assert.Equal(MarkCommand.Failed, await RunAsync());
        Assert.Contains("no such host", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheKeyIsSentAndNeverShown()
    {
        _server.Override = _ => new HttpResponseMessage(HttpStatusCode.Unauthorized);

        await RunAsync();

        Assert.Equal(["invented-key"], _server.Requests[0].Headers.GetValues("X-Api-Key"));
        Assert.DoesNotContain("invented-key", _output.ToString() + _error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--dependency-track", "https://hub.example.com")]
    [InlineData("--dependency-track", "hub.example.com")]
    public async Task TheCommandLineIsUnderstoodAndNothingRunsWithoutAKeyOrAProperAddress(params string[] hub)
    {
        Assert.True(string.IsNullOrEmpty(Environment.GetEnvironmentVariable(DependencyTrackConnection.KeyVariable)));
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
        Assert.NotEmpty(MarkCommand.Create().Parse(["--environments", ".", "--dependency-track", "https://hub.example.com", "--max-age-days", days]).Errors);
    }

    private System.Text.Json.Nodes.JsonObject AddApplication(string name, string version)
    {
        var project = _server.Add(name, version);
        project["classifier"] = "APPLICATION";
        project["lastBomImport"] = 1;
        return project;
    }

    private static HttpResponseMessage? Refuse(HttpRequestMessage request, System.Text.Json.Nodes.JsonObject project, HttpStatusCode status) =>
        (request.Method == HttpMethod.Patch) && request.RequestUri!.AbsolutePath.EndsWith(project["uuid"]!.GetValue<string>(), StringComparison.Ordinal)
            ? new HttpResponseMessage(status)
            : null;

    private Task<int> RunAsync(bool dryRun = false, string? folder = null, bool deactivateApplications = false) => MarkCommand.RunAsync(
        new DependencyTrackHub(new DependencyTrackClient(_client, new Uri("https://hub.example.com/"), "invented-key")),
        new DirectoryInfo(folder ?? _folder.Directory.FullName), [], EnvironmentFile.Now, TimeSpan.FromDays(2), deactivateApplications, dryRun, _output, _error, TestContext.Current.CancellationToken);

    private void Write(string path, string name, string? cluster, params (string Name, string Version)[] containers) =>
        _folder.Write(path, EnvironmentFile.Create(name, cluster, containers).ToBytes());
}
