using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Tests;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>"vardhall link" and "vardhall unlink" through the hub and the plugin, up to a fake Dependency-Track.</summary>
public sealed class LinkCommandTests : IAsyncLifetime
{
    private const string Test = "environments/contoso/test";
    private const string Shop = $"containers/{EnvironmentFile.Shop}/2.0";

    private readonly TemporaryFolder _folder = new();
    private readonly StringWriter _output = new() { NewLine = "\n" };
    private readonly StringWriter _error = new() { NewLine = "\n" };
    private CommandHost _host = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private FakeHub Hub => _host.Hub;

    private FakeDependencyTrack Server => _host.Hub.Server;

    private LinkWorker Worker => _host.Services.GetRequiredService<LinkWorker>();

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
    public async Task OneCallConcernsOneEnvironment()
    {
        AddSuite("7.0");
        AddSuite("7.1");
        foreach (var name in new[] { "test", "staging", "production" })
        {
            await LinkAsync($"environments/contoso/{name}", "bundles/contoso-suite/7.0");
        }

        var before = await GetPlacesAsync();
        _host.Time.Now = _host.Time.Now.AddDays(1);
        Assert.Equal("New: bundles/contoso-suite/7.1\nNot there any more: bundles/contoso-suite/7.0\nenvironments/contoso/test: 1 new, 1 not there any more, 0 as before\n", await LinkAsync(Test, "bundles/contoso-suite/7.1"));

        var after = await GetPlacesAsync();
        Assert.Equal("bundles/contoso-suite/7.1", Assert.Single(after["contoso/test"].Links).Target.Path);
        foreach (var name in new[] { "contoso/staging", "contoso/production" })
        {
            Assert.Equal(before[name].Links, after[name].Links);
        }

        await Worker.RunOnceAsync(Token);
        Assert.Equal(["env:contoso/test"], FakeDependencyTrack.GetTags(Find(EnvironmentFile.Shop, "7.1")));
        Assert.Equal(["env:contoso/production", "env:contoso/staging"], FakeDependencyTrack.GetTags(Find(EnvironmentFile.Shop, "7.0")).Order());
    }

    [Fact]
    public async Task ALinkLeadsToEverythingInside()
    {
        AddSuite("7.0");

        await LinkAsync(Test, "bundles/contoso-suite/7.0");

        Assert.Equal(
            $"""
            environments/contoso/test
              bundles/contoso-suite/7.0
                containers/{EnvironmentFile.Shop}/7.0
                  applications/cart/7.0

            """.ReplaceLineEndings("\n"),
            await ShowAsync(Test));
        var environment = await GetAsync<EnvironmentDetail>("environment?name=contoso/test");
        Assert.Equal((1, 1, true), (environment.Applications.Count, environment.Containers.Count, Assert.Single(environment.Bundles).IsLinked));
        Assert.Equal(_host.Time.Now.AddMinutes(-6), environment.Age.From);
    }

    [Fact]
    public async Task AWrongLinkIsTakenAway()
    {
        Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "1.0");
        Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0");
        await LinkAsync(Test, $"containers/{EnvironmentFile.Shop}/1.0", Shop);

        Assert.Equal(LinkCommand.Done, await RunUnlinkAsync(Test, Shop, "bundles/other/1"));
        Assert.Contains("Nothing to take away, it was not linked: bundles/other/1\n", _output.ToString(), StringComparison.Ordinal);
        await Worker.RunOnceAsync(Token);

        Assert.Equal(["env:contoso/test"], FakeDependencyTrack.GetTags(Find(EnvironmentFile.Shop, "1.0")));
        var other = Find(EnvironmentFile.Shop, "2.0");
        Assert.Empty(FakeDependencyTrack.GetTags(other));
        // Nothing becomes inactive before builds can expire
        Assert.True(other["active"]!.GetValue<bool>());

        await RunUnlinkAsync(Test, $"containers/{EnvironmentFile.Shop}/1.0");
        Assert.Empty(await GetPlacesAsync());
    }

    [Fact]
    public async Task OnlyACompleteListTakesAway()
    {
        await LinkAsync("clusters/cluster-1", Shop);
        await LinkFileAsync(Create("contoso/test", (EnvironmentFile.Shop, "1.0"), (EnvironmentFile.Ingress, "1.0")));
        var incomplete = Create("contoso/test", (EnvironmentFile.Shop, "2.0"));
        incomplete.Remove("compositions");

        Assert.Equal(LinkCommand.DoneWithProblems, await LinkFileAsync(incomplete));
        Assert.Contains("incomplete, so nothing was taken away", _error.ToString(), StringComparison.Ordinal);
        Assert.Equal(4, (await GetPlacesAsync())["contoso/test"].Links.Count);

        Assert.Equal(LinkCommand.Done, await LinkFileAsync(Create("contoso/test", (EnvironmentFile.Shop, "2.0"))));
        Assert.Equal(["clusters/cluster-1", Shop], (await GetPlacesAsync())["contoso/test"].Links.Select(x => x.Target.Path).Order(StringComparer.Ordinal));

        var older = Create("contoso/test", (EnvironmentFile.Shop, "3.0"));
        older["metadata"]!["timestamp"] = "2026-01-31T21:59:59Z";
        Assert.Equal(LinkCommand.Failed, await LinkFileAsync(older));
        Assert.Contains("Nothing was changed. The file is from 2026-01-31 21:59 UTC, and the last one is newer", _error.ToString(), StringComparison.Ordinal);
        Assert.Equal(2, (await GetPlacesAsync())["contoso/test"].Links.Count);
    }

    [Fact]
    public async Task AListOfWhatRunsIsLinked()
    {
        Hub.AddBuild("CONTAINER", "docker.io/library/nginx", "1.29");
        await LinkAsync(Test, Shop);

        // Nobody reported what the cluster runs
        Assert.Equal(LinkCommand.DoneWithProblems, await RunListAsync("{\"Image\":\"nginx:1.29\"}\n{\"Image\":\"ended:1\",\"State\":\"exited\"}", paths: "clusters/cluster-1"));
        Assert.Equal(["clusters/cluster-1", "containers/docker.io/library/nginx/1.29", Shop], await GetLinksAsync());
        Assert.DoesNotContain("no SBOM in the hub: containers/docker.io", _output.ToString(), StringComparison.Ordinal);

        // Nothing else runs there, but that says nothing about the cluster
        _host.Time.Now = DateTimeOffset.UtcNow;
        _error.GetStringBuilder().Clear();
        await RunListAsync("{\"Image\":\"nginx:1.29\"}", isComplete: true);
        Assert.Contains($"Not there any more: {Shop}", _output.ToString(), StringComparison.Ordinal);
        Assert.Equal(["clusters/cluster-1", "containers/docker.io/library/nginx/1.29"], await GetLinksAsync());
    }

    [Fact]
    public async Task AnImageWithoutANameNeedsAttentionAndTakesNothingAway()
    {
        _host.Time.Now = DateTimeOffset.UtcNow;
        await LinkAsync(Test, Shop);

        Assert.Equal(LinkCommand.DoneWithProblems, await RunListAsync("{\"Image\":\"nginx:1.29\"}\n{\"Image\":\"1a83f8503a70\"}", isComplete: true));

        Assert.Contains("Attention: 1a83f8503a70 runs there without a name and a tag", _error.ToString(), StringComparison.Ordinal);
        Assert.Equal(["containers/docker.io/library/nginx/1.29", Shop], await GetLinksAsync());
    }

    [Theory]
    [InlineData("{\"Image\":\"1a83f8503a70\"}", false, null, "No image in the list has a name and a tag: 1a83f8503a70")]
    [InlineData("{\"Image\":\"nginx\"}", true, "clusters/cluster-1", "With --complete, the list alone")]
    [InlineData("[]", true, null, "Nothing in the list runs")]
    public async Task AListThatSaysNothingIsRefused(string list, bool isComplete, string? path, string expected)
    {
        Assert.Equal(LinkCommand.Failed, await RunListAsync(list, isComplete, path == null ? [] : [path]));

        Assert.StartsWith("Nothing was changed. ", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains(expected, _error.ToString(), StringComparison.Ordinal);
        Assert.Empty(await GetPlacesAsync());
    }

    [Fact]
    public async Task TheListCanBeAFile()
    {
        _host.Time.Now = DateTimeOffset.UtcNow;
        _folder.Write("pods.json", """{ "kind": "List", "items": [{ "kind": "Pod", "spec": { "containers": [{ "image": "nginx:1.29" }] } }] }""");

        Assert.Equal(LinkCommand.Done, await LinkCommand.RunRunningAsync(_host.CreateClient(), Test, [], _folder.GetPath("pods.json"), null, true, null, false, () => throw new InvalidOperationException(), _output, _error, Token));
        Assert.Equal(["containers/docker.io/library/nginx/1.29"], await GetLinksAsync());

        // The time of the file is the one of the list
        await LinkAsync(Test, Shop);
        File.SetLastWriteTimeUtc(_folder.GetPath("pods.json"), DateTime.UtcNow.AddHours(-2));
        Assert.Equal(LinkCommand.Failed, await LinkCommand.RunRunningAsync(_host.CreateClient(), Test, [], _folder.GetPath("pods.json"), null, true, null, false, () => Stream.Null, _output, _error, Token));
        Assert.Contains("the last one is newer", _error.ToString(), StringComparison.Ordinal);
        Assert.Equal(["containers/docker.io/library/nginx/1.29", Shop], await GetLinksAsync());
    }

    [Theory]
    [InlineData(null, false, "--complete needs --running")]
    [InlineData("", false, "--running needs the name of a file")]
    [InlineData("-", true, "Either --running or --from")]
    public async Task OptionsThatDoNotFitAreRefused(string? running, bool hasFile, string expected)
    {
        Assert.Equal(LinkCommand.Failed, await LinkCommand.RunRunningAsync(_host.CreateClient(), Test, [], running, hasFile ? new FileInfo(_folder.GetPath("list.json")) : null, true, null, false, () => Stream.Null, _output, _error, Token));

        Assert.StartsWith($"Nothing was changed. {expected}", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnOldListNeedsAttention()
    {
        _host.Time.Now = EnvironmentFile.Now.AddDays(31);

        Assert.Equal(LinkCommand.DoneWithProblems, await LinkFileAsync(Create("contoso/test", (EnvironmentFile.Shop, "2.0"))));

        Assert.Contains("The file is old, from 2026-01-31.", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheCommandDoesNotWaitForDependencyTrack()
    {
        Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0", active: false);
        var (started, gate) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new ManualResetEventSlim());
        Hub.Override = x =>
        {
            if (x.Method == HttpMethod.Patch)
            {
                started.TrySetResult();
                gate.Wait(TimeSpan.FromSeconds(30), Token);
            }

            return null;
        };

        await Worker.StartAsync(Token);
        await LinkAsync(Test, Shop).WaitAsync(TimeSpan.FromSeconds(10), Token);
        // The worker noticed it by itself
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);
        Assert.Contains("contoso/test", (await GetPlacesAsync()).Keys);

        gate.Set();
        var limit = System.Diagnostics.Stopwatch.StartNew();
        while (!Find(EnvironmentFile.Shop, "2.0")["active"]!.GetValue<bool>())
        {
            Assert.True(limit.Elapsed < TimeSpan.FromSeconds(30), "The build is still inactive.");
            await Task.Delay(50, Token);
        }

        await Worker.StopAsync(Token);
        Assert.False(_host.Services.GetRequiredService<Microsoft.Extensions.Hosting.IHostApplicationLifetime>().ApplicationStopping.IsCancellationRequested);
    }

    [Fact]
    public async Task WhatHasNoSbomIsNamedAndShown()
    {
        Server.AddBundle("contoso-suite", "7.0", (EnvironmentFile.Shop, "7.0", [("cart", "7.0")]));

        Assert.Equal(
            $"""
            New: bundles/contoso-suite/7.0
            Not checked, no SBOM in the hub: applications/cart/7.0
            Not checked, no SBOM in the hub: containers/{EnvironmentFile.Shop}/7.0
            environments/contoso/test: 1 new, 0 not there any more, 0 as before

            """.ReplaceLineEndings("\n"),
            await LinkAsync(Test, "bundles/contoso-suite/7.0"));

        var missing = (await GetAsync<Overview>("overview")).Missing;
        Assert.Equal([EnvironmentFile.Shop, "cart"], missing.Select(x => x.Build.Name).OrderDescending(StringComparer.Ordinal));
        Assert.All(missing, x => Assert.Equal(["contoso/test"], x.Environments));
    }

    [Fact]
    public async Task ASimilarNameNeedsAttention()
    {
        Hub.AddBuild("CONTAINER", "mirror.example.com/web/shop", "2.0");
        Hub.AddBuild("APPLICATION", "Cart", "1.0-RC");

        Assert.Equal(LinkCommand.DoneWithProblems, await RunAsync(Test, Shop, "applications/cart/1.0-rc"));

        Assert.Contains("applications/cart/1.0-rc is not in the hub, but applications/Cart/1.0-RC is.", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains($"{Shop} is not in the hub, but containers/mirror.example.com/web/shop/2.0 is.", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AClusterThatNobodyReportedNeedsAttentionAndTheAgeIsNotKnown()
    {
        Assert.Equal(LinkCommand.DoneWithProblems, await RunAsync(Test, "clusters/cluser-1", "bundles/suite/1"));
        Assert.Contains("Nobody reported what clusters/cluser-1 runs", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains("Not checked, no SBOM in the hub: clusters/cluser-1", _output.ToString(), StringComparison.Ordinal);
        Assert.Null((await GetAsync<EnvironmentDetail>("environment?name=contoso/test")).Age.From);

        // Taking something away works as it was asked for
        Assert.Equal(LinkCommand.Done, await RunUnlinkAsync(Test, "bundles/other/1"));

        await LinkAsync("clusters/cluser-1", Shop);
        Assert.NotNull((await GetAsync<EnvironmentDetail>("environment?name=contoso/test")).Age.From);
    }

    [Fact]
    public async Task ALinkedChartIsInUseAndASearchNamesTheEnvironment()
    {
        var chart = Hub.AddBuild("APPLICATION", "contoso-chart", "1.0");
        Hub.Vulnerabilities["NVD/CVE-2026-1"] = ([], [chart]);

        await LinkAsync(Test, "applications/contoso-chart/1.0");

        var affected = await _host.CreateClient().FindAffectedAsync("CVE-2026-1", Token);
        Assert.Equal(["contoso/test"], Assert.Single(affected.Builds).Environments);
        Assert.Equal("contoso-chart", Assert.Single((await GetAsync<EnvironmentDetail>("environment?name=contoso/test")).Applications).Build.Name);
    }

    [Fact]
    public async Task ADryRunChangesNothing()
    {
        Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0", tags: "env:from-before");

        Assert.Equal(LinkCommand.Done, await RunAsync(Test, isDryRun: true, Shop));

        Assert.Equal($"New: {Shop}\nenvironments/contoso/test: 1 new, 0 not there any more, 0 as before. Nothing was changed, because this is a dry run\n", _output.ToString());
        Assert.All(Server.Requests, x => Assert.Equal(HttpMethod.Get, x.Method));
        Assert.Null(await _host.Services.GetRequiredService<IPlaceStore>().GetAsync(Token));
    }

    [Theory]
    [InlineData(Test, "bundles/contoso-suite/", "is a folder")]
    [InlineData(Test, "bundles/contoso-suite", "has no version")]
    [InlineData(Test, "environments/other", "nothing can run an environment")]
    [InlineData("clusters/one", "clusters/two", "only an environment can be on a cluster")]
    [InlineData("bundles/contoso-suite/1", Shop, "is not one environment or cluster")]
    [InlineData("environments/contoso/", Shop, "is not one environment or cluster")]
    public async Task OneWrongPathStopsItBeforeTheHubIsUsed(string place, string path, string expected)
    {
        Assert.Equal(LinkCommand.Failed, await RunAsync(place, "bundles/right/1", path));

        Assert.StartsWith("Nothing was changed. ", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains(expected, _error.ToString(), StringComparison.Ordinal);
        Assert.Empty(Hub.Paths);
    }

    [Theory]
    [InlineData("bundles/contoso-suite/1", "bundles/Contoso-Suite/2")]
    [InlineData("clusters/one", "clusters/two")]
    [InlineData("clusters/contoso/test", Shop)]
    public async Task WhatCannotBothBeIsRefused(string first, string second)
    {
        Assert.Equal(LinkCommand.Failed, await RunAsync(Test, first, second));

        Assert.StartsWith("Nothing was changed. ", _error.ToString(), StringComparison.Ordinal);
        Assert.True((await GetPlacesAsync()).Count == 0);
    }

    [Theory]
    [InlineData("environments/other")]
    [InlineData("clusters/contoso/test")]
    public async Task AListForSomethingElseIsRefused(string place)
    {
        _folder.Write("list.json", Create("contoso/test", (EnvironmentFile.Shop, "2.0")).ToJsonString());

        Assert.Equal(LinkCommand.Failed, await LinkCommand.RunAsync(_host.CreateClient(), place, [], new FileInfo(_folder.GetPath("list.json")), null, false, _output, _error, Token));

        Assert.Contains("The file is for environments/contoso/test", _error.ToString(), StringComparison.Ordinal);
        Assert.Empty(Hub.Paths);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData(null)]
    public async Task AListThatCannotBeReadIsRefused(string? content)
    {
        if (content != null)
        {
            _folder.Write("list.json", content);
        }

        Assert.Equal(LinkCommand.Failed, await LinkCommand.RunAsync(_host.CreateClient(), Test, [], new FileInfo(_folder.GetPath("list.json")), null, false, _output, _error, Token));

        Assert.StartsWith("Nothing was changed. ", _error.ToString(), StringComparison.Ordinal);
        Assert.Empty(Hub.Paths);
    }

    [Fact]
    public async Task WithoutTheBuildsNothingIsSaved()
    {
        Hub.Override = _ => throw new HttpRequestException("no such host");

        Assert.Equal(LinkCommand.Failed, await RunAsync(Test, Shop));

        Assert.Contains("Nothing was changed. Dependency-Track cannot be reached.", _error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(SourcePlugin.SourceKey, _output.ToString() + _error, StringComparison.Ordinal);
        Assert.Null(await _host.Services.GetRequiredService<IPlaceStore>().GetAsync(Token));
    }

    [Fact]
    public async Task ABuildThatIsRefusedDoesNotStopTheOthersAndIsShown()
    {
        var refused = Hub.AddBuild("CONTAINER", EnvironmentFile.Ingress, "3.0", active: false);
        Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0", active: false);
        Hub.Override = x => (x.Method == HttpMethod.Patch) && x.RequestUri!.AbsolutePath.EndsWith(refused["uuid"]!.GetValue<string>(), StringComparison.Ordinal) ? FakeHub.Refuse(HttpStatusCode.Conflict) : null;
        await LinkAsync(Test, Shop, $"containers/{EnvironmentFile.Ingress}/3.0");

        await Worker.RunOnceAsync(Token);

        Assert.True(Find(EnvironmentFile.Shop, "2.0")["active"]!.GetValue<bool>());
        Assert.False(refused["active"]!.GetValue<bool>());
        await ShowAsync(Test);
        Assert.Contains("Attention: Dependency-Track could not be told about all the builds", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains("could not be told", await _host.Client.GetStringAsync(new Uri("api/overview", UriKind.Relative), Token), StringComparison.Ordinal);

        // The next round tries it again
        Hub.Override = _ => null;
        await Worker.RunOnceAsync(Token);
        Assert.True(refused["active"]!.GetValue<bool>());
        _error.GetStringBuilder().Clear();
        await ShowAsync(Test);
        Assert.Empty(_error.ToString());
    }

    [Fact]
    public async Task ARoundWithoutNewsOnlyReads()
    {
        AddSuite("7.0");
        await LinkAsync(Test, "bundles/contoso-suite/7.0");
        await Worker.RunOnceAsync(Token);
        Server.Requests.Clear();

        await LinkAsync(Test, "bundles/contoso-suite/7.0");
        await Worker.RunOnceAsync(Token);

        Assert.All(Server.Requests, x => Assert.Equal(HttpMethod.Get, x.Method));
    }

    [Fact]
    public async Task ATagAddedDuringTheRoundIsKept()
    {
        var project = Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0");
        await LinkAsync(Test, Shop);
        Hub.Override = request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith(project["uuid"]!.GetValue<string>(), StringComparison.Ordinal) && (request.Method == HttpMethod.Get))
            {
                project["tags"]!.AsArray().Add((JsonNode)new JsonObject { ["name"] = "reviewed" });
                project["isLatest"] = true;
            }

            return null;
        };

        await Worker.RunOnceAsync(Token);

        Assert.Equal(["reviewed", "env:contoso/test"], FakeDependencyTrack.GetTags(project));
        Assert.True(project["isLatest"]!.GetValue<bool>());
    }

    [Fact]
    public async Task TheTagsAreNotReadAfterTheFirstChange()
    {
        var before = Hub.AddBuild("CONTAINER", EnvironmentFile.Ingress, "1.0", tags: "env:from-before");
        await LinkAsync(Test, Shop);
        before["tags"] = new JsonArray(new JsonObject { ["name"] = "env:by-hand" });

        Assert.Equal("environments/contoso/test\nenvironments/from-before\n", await ShowAsync("environments/"));
        await Worker.RunOnceAsync(Token);
        Assert.Equal(["env:from-before"], FakeDependencyTrack.GetTags(before));
    }

    [Fact]
    public async Task NothingRunsWithoutAKeyOrAProperAddress()
    {
        Assert.True(string.IsNullOrEmpty(Environment.GetEnvironmentVariable(VardhallConnection.KeyVariable)));
        foreach (var hub in new[] { "https://hub.example.com", "hub.example.com" })
        {
            foreach (var result in new[] { LinkCommand.Create().Parse([Test, Shop, "bundles/a/1", "--hub", hub, "--dry-run"]), LinkCommand.Create().Parse([Test, "--from", "list.json", "--hub", hub]), LinkCommand.CreateUnlink().Parse([Test, Shop, "--hub", hub]) })
            {
                Assert.Empty(result.Errors);
                Assert.Equal(LinkCommand.Failed, await result.InvokeAsync(cancellationToken: Token));
            }
        }
    }

    private static JsonObject Create(string name, params (string Name, string Version)[] containers) => EnvironmentFile.Create(name, "cluster-1", containers);

    private void AddSuite(string version)
    {
        Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, version);
        Hub.AddBuild("APPLICATION", "cart", version);
        Server.AddBundle("contoso-suite", version, (EnvironmentFile.Shop, version, [("cart", version)]));
    }

    private JsonObject Find(string name, string version) => Server.Projects.Single(x => (x["name"]!.GetValue<string>() == name) && (x["version"]!.GetValue<string>() == version));

    private async Task<Dictionary<string, Place>> GetPlacesAsync() => (await _host.Services.GetRequiredService<IPlaceStore>().GetAsync(Token) ?? []).ToDictionary(x => x.Name);

    private async Task<T> GetAsync<T>(string address)
    {
        // A reading is kept for a while
        _host.Time.Now = _host.Time.Now.AddMinutes(6);
        using var response = await _host.Client.GetAsync(new Uri($"api/{address}", UriKind.Relative), Token);
        var type = (System.Text.Json.Serialization.Metadata.JsonTypeInfo<Answer<T>>)ApiJsonContext.Default.GetTypeInfo(typeof(Answer<T>))!;
        return System.Text.Json.JsonSerializer.Deserialize(await response.Content.ReadAsStringAsync(Token), type)!.Content;
    }

    private async Task<string> ShowAsync(string path)
    {
        using var output = new StringWriter { NewLine = "\n" };
        Assert.True(await ListCommand.RunAsync(_host.CreateClient(), path, false, output, _error, Token) == ListCommand.Done, _error.ToString());
        return TreeText.RemoveTimes(output.ToString());
    }

    private async Task<string> LinkAsync(string place, params string[] paths)
    {
        _output.GetStringBuilder().Clear();
        Assert.True(await RunAsync(place, paths) == LinkCommand.Done, _error.ToString());
        return _output.ToString();
    }

    private Task<int> LinkFileAsync(JsonObject file)
    {
        _folder.Write("list.json", file.ToJsonString());
        return LinkCommand.RunAsync(_host.CreateClient(), Test, [], new FileInfo(_folder.GetPath("list.json")), null, false, _output, _error, Token);
    }

    private Task<int> RunAsync(string place, params string[] paths) => RunAsync(place, isDryRun: false, paths);

    private Task<int> RunAsync(string place, bool isDryRun, params string[] paths) => LinkCommand.RunAsync(_host.CreateClient(), place, paths, null, null, isDryRun, _output, _error, Token);

    private Task<int> RunListAsync(string list, bool isComplete = false, params string[] paths) => LinkCommand.RunRunningAsync(_host.CreateClient(), Test, paths, "-", null, isComplete, null, false, () => new MemoryStream(System.Text.Encoding.UTF8.GetBytes(list)), _output, _error, Token);

    private async Task<IEnumerable<string>> GetLinksAsync() => (await GetPlacesAsync())["contoso/test"].Links.Select(x => x.Target.Path).Order(StringComparer.Ordinal);

    private Task<int> RunUnlinkAsync(string place, params string[] paths) => LinkCommand.RunUnlinkAsync(_host.CreateClient(), place, paths, false, _output, _error, Token);
}
