using System.Net;
using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Vulnerabilities;

namespace Yextly.Vardhall.Collector.Tests;

public sealed class AffectedCommandTests : IDisposable
{
    private const string Cve = "CVE-2026-1000";
    private const string Ghsa = "GHSA-aaaa-bbbb-cccc";

    private readonly FakeDependencyTrack _server = new();
    private readonly HttpClient _client;
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    // By "source/number": the other names, and the projects
    private readonly Dictionary<string, (JsonArray Aliases, List<JsonObject> Projects)> _records = [];

    public AffectedCommandTests()
    {
        _client = new HttpClient(_server, disposeHandler: false);
        _server.Override = Answer;
    }

    public void Dispose()
    {
        _client.Dispose();
        _server.Dispose();
        _output.Dispose();
        _error.Dispose();
    }

    [Theory]
    [InlineData(Cve)]
    [InlineData(Ghsa)]
    [InlineData(" cve-2026-1000 ")]
    public async Task TheBuildsAreFoundUnderAnyName(string name)
    {
        var shop = _server.Add(EnvironmentFile.Shop, "1.0", tags: ["env:cluster-a/quillfern/test", "env:cluster-a", "reviewed"]);
        _server.Add(EnvironmentFile.Shop, "2.0", tags: "env:cluster-b");
        Record("NVD", Cve, new JsonObject { ["cveId"] = Cve, ["ghsaId"] = Ghsa });
        Record("GITHUB", Ghsa, new JsonObject { ["cveId"] = Cve, ["ghsaId"] = Ghsa }, shop);

        Assert.Equal(AffectedCommand.Done, await RunAsync(name));

        Assert.Contains($"{EnvironmentFile.Shop}:1.0: cluster-a, cluster-a/quillfern/test", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("1 builds, 2 environments", _output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("cluster-b", _output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("reviewed", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task NamesOfNamesAreFollowedAndACircleEnds()
    {
        var shop = _server.Add(EnvironmentFile.Shop, "1.0");
        Record("NVD", Cve, new JsonObject { ["ghsaId"] = Ghsa });
        Record("GITHUB", Ghsa, new JsonObject { ["osvId"] = "OSV-1", ["cveId"] = Cve });
        Record("OSV", "OSV-1", new JsonObject { ["ghsaId"] = Ghsa }, shop);

        Assert.Equal(AffectedCommand.Done, await RunAsync(Cve));

        Assert.Contains($"{Cve} is also {Ghsa}, OSV-1", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("1 builds", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABuildFoundUnderTwoNamesIsListedOnce()
    {
        var shop = _server.Add(EnvironmentFile.Shop, "1.0");
        Record("NVD", Cve, new JsonObject { ["ghsaId"] = Ghsa }, shop);
        Record("GITHUB", Ghsa, null, shop);

        Assert.Equal(AffectedCommand.Done, await RunAsync(Cve));

        Assert.Contains("1 builds, 0 environments", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("not marked as in use", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANameWithoutARecordOfItsOwnIsNoProblem()
    {
        Record("NVD", Cve, new JsonObject { ["ghsaId"] = Ghsa });

        Assert.Equal(AffectedCommand.Done, await RunAsync(Cve));

        Assert.Contains("no active build.", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnApplicationSaysThatItsPlaceIsNotKnown()
    {
        var application = _server.Add("shop-service", "1.0");
        application["classifier"] = "APPLICATION";
        Record("NVD", Cve, null, application);

        Assert.Equal(AffectedCommand.Done, await RunAsync(Cve));

        Assert.Contains("shop-service:1.0: in no bundle, so where it runs is not known", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnApplicationIsListedWithItsEnvironmentsAndBundles()
    {
        var application = _server.Add("shop-service", "1.0", tags: "env:cluster-b");
        application["classifier"] = "APPLICATION";
        application["lastBomImport"] = 1;
        _server.AddBundle("suite", "7.0", (EnvironmentFile.Shop, "2.0", [("Shop-Service", "1.0")]));
        _server.AddBundle("suite", "7.1", (EnvironmentFile.Shop, "2.1", [("shop-service", "1.0")]));
        _server.AddBundle("suite", "6.0", (EnvironmentFile.Shop, "1.0", [("shop-service", "1.0")]))["active"] = false;
        _server.AddBundle("suite", "8.0", (EnvironmentFile.Shop, "3.0", [("shop-service", "2.0")]));
        Record("NVD", Cve, null, application);

        Assert.Equal(AffectedCommand.Done, await RunAsync(Cve));

        Assert.Contains($"shop-service:1.0: cluster-b (delivered by suite:7.0, suite:7.1){Environment.NewLine}", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnApplicationOfABundleThatNobodyRunsIsNotInUse()
    {
        var application = _server.Add("shop-service", "1.0");
        application["classifier"] = "APPLICATION";
        application["lastBomImport"] = 1;
        _server.AddBundle("suite", "7.0", (EnvironmentFile.Shop, "2.0", [("shop-service", "1.0")]));
        Record("NVD", Cve, null, application);

        Assert.Equal(AffectedCommand.Done, await RunAsync(Cve));

        Assert.Contains("shop-service:1.0: in no container marked as in use (delivered by suite:7.0)", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnApplicationUploadedAfterTheLastMarkIsInUseWhereItsContainerIs()
    {
        var application = _server.Add("shop-service", "1.0");
        application["classifier"] = "APPLICATION";
        application["lastBomImport"] = 1;
        _server.Add(EnvironmentFile.Shop, "2.0", tags: ["env:cluster-b", "line:2"]);
        _server.Add(EnvironmentFile.Shop, "1.0", tags: "env:cluster-c");
        _server.AddBundle("suite", "7.0", (EnvironmentFile.Shop, "2.0", [("shop-service", "1.0")]));
        Record("NVD", Cve, null, application);

        Assert.Equal(AffectedCommand.Done, await RunAsync(Cve));

        Assert.Contains("shop-service:1.0: cluster-b (delivered by suite:7.0)", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("1 builds, 1 environments: cluster-b", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("installed without a bundle", _output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("NVD")]
    [InlineData("GITHUB")]
    [InlineData("OSV")]
    [InlineData("INTERNAL")]
    [InlineData("OSSINDEX")]
    [InlineData("SNYK")]
    [InlineData("VULNDB")]
    [InlineData("CX")]
    [InlineData("JVN")]
    [InlineData("UNKNOWN")]
    public async Task EverySourceIsSearched(string source)
    {
        Record(source, "X-1", null, _server.Add(EnvironmentFile.Shop, "1.0"));

        Assert.Equal(AffectedCommand.Done, await RunAsync("X-1"));
        Assert.Contains("1 builds", _output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("cveId")]
    [InlineData("ghsaId")]
    [InlineData("osvId")]
    [InlineData("internalId")]
    [InlineData("sonatypeId")]
    [InlineData("snykId")]
    [InlineData("vulnDbId")]
    [InlineData("cxId")]
    [InlineData("gsdId")]
    public async Task EveryKindOfNameIsFollowed(string field)
    {
        Record("NVD", Cve, new JsonObject { [field] = "X-1" });
        Record("INTERNAL", "X-1", null, _server.Add(EnvironmentFile.Shop, "1.0"));

        Assert.Equal(AffectedCommand.Done, await RunAsync(Cve));
        Assert.Contains("1 builds", _output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[{}]")]
    [InlineData("[null]")]
    [InlineData("""[{ "ghsaId": "GHSA-aaaa-bbbb-cccc" }, {}]""")]
    [InlineData("""{ "ghsaId": "GHSA-aaaa-bbbb-cccc" }""")]
    public async Task ANameThatCannotBeFollowedIsAFailure(string aliases)
    {
        _server.Override = x => x.RequestUri!.AbsolutePath.EndsWith($"NVD/vuln/{Cve}", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$"""{ "vulnId": "{{Cve}}", "aliases": {{aliases}} }""") }
            : Answer(x);

        Assert.Equal(AffectedCommand.Failed, await RunAsync(Cve));
        Assert.Empty(_output.ToString());
    }

    [Fact]
    public async Task AWrongAddressIsAFailureAndNotAnUnknownNumber()
    {
        _server.Override = _ => new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("<html>Not found</html>") };

        Assert.Equal(AffectedCommand.Failed, await RunAsync(Cve));
    }

    [Fact]
    public async Task ANumberInLowerCaseIsFoundToo()
    {
        Record("OSV", "MAL-2026-1", null, _server.Add(EnvironmentFile.Shop, "1.0"));

        Assert.Equal(AffectedCommand.Done, await RunAsync("mal-2026-1"));
        Assert.Contains("1 builds", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ObsoleteBuildsAreMentionedButNotCountedAsActive()
    {
        Record("NVD", Cve, null, _server.Add(EnvironmentFile.Shop, "1.0", active: false));

        Assert.Equal(AffectedCommand.Done, await RunAsync(Cve));

        Assert.Contains("no active build", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains($"1 obsolete builds contain it too: {EnvironmentFile.Shop}:1.0", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("Not included: findings that somebody suppressed", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AllPagesOfTheProjectsAreRead()
    {
        Record("NVD", Cve, null, [.. Enumerable.Range(1, 101).Select(x => _server.Add(EnvironmentFile.Shop, $"{x}.0"))]);

        Assert.Equal(AffectedCommand.Done, await RunAsync(Cve));
        Assert.Contains("101 builds", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUnknownNumberIsNotCalledSafe()
    {
        Assert.Equal(AffectedCommand.Unknown, await RunAsync(Cve));

        Assert.Contains("does not mean that nothing is affected", _error.ToString(), StringComparison.Ordinal);
        Assert.Empty(_output.ToString());
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task ASearchThatStopsHalfwayShowsNoResult(HttpStatusCode status)
    {
        var shop = _server.Add(EnvironmentFile.Shop, "1.0");
        Record("NVD", Cve, new JsonObject { ["ghsaId"] = Ghsa }, shop);
        _server.Override = x => x.RequestUri!.AbsolutePath.Contains($"GITHUB/vuln/{Ghsa}", StringComparison.Ordinal) ? new HttpResponseMessage(status) : Answer(x);

        Assert.Equal(AffectedCommand.Failed, await RunAsync(Cve));

        Assert.Empty(_output.ToString());
        Assert.Contains($"{(int)status}", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABuildThatDisappearsDuringTheSearchIsNotLeftOutSilently()
    {
        Record("NVD", Cve, null, new JsonObject { ["uuid"] = Guid.NewGuid().ToString() });

        Assert.Equal(AffectedCommand.Failed, await RunAsync(Cve));
        Assert.Contains("Try again", _error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<html>")]
    [InlineData("[]")]
    [InlineData("5")]
    public async Task AnUnexpectedAnswerIsAFailureAndNotACrash(string content)
    {
        _server.Override = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) };

        Assert.Equal(AffectedCommand.Failed, await RunAsync(Cve));
    }

    [Fact]
    public async Task ANumberCannotReachAnotherAddressOfTheHub()
    {
        Assert.Equal(AffectedCommand.Unknown, await RunAsync("../../project?x="));

        Assert.All(_server.Requests, x => Assert.StartsWith("/api/v1/vulnerability/source/", x.RequestUri!.AbsolutePath, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnEmptyNumberIsRejected()
    {
        Assert.Equal(AffectedCommand.Failed, await RunAsync(" "));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task TheCommandLineIsUnderstoodAndNothingRunsWithoutAKey()
    {
        Assert.True(string.IsNullOrEmpty(Environment.GetEnvironmentVariable(DependencyTrackConnection.KeyVariable)));
        var result = AffectedCommand.Create().Parse([Cve, "--dependency-track", "https://hub.example.com"]);

        Assert.Empty(result.Errors);
        Assert.Equal(AffectedCommand.Failed, await result.InvokeAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    private void Record(string source, string name, JsonObject? alias, params JsonObject[] projects) =>
        _records[$"{source}/{name}"] = (alias == null ? [] : new JsonArray(alias), [.. projects]);

    private HttpResponseMessage? Answer(HttpRequestMessage request)
    {
        const string Prefix = "/api/v1/vulnerability/source/";
        var path = request.RequestUri!.AbsolutePath;
        if (!path.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var parts = path[Prefix.Length..].Split('/');
        // The hub compares the number with its exact case
        if (!_records.TryGetValue($"{parts[0]}/{parts[2]}", out var record))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("The vulnerability could not be found.") };
        }

        if (parts.Length == 3)
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new JsonObject { ["vulnId"] = parts[2], ["aliases"] = record.Aliases.DeepClone() }.ToJsonString()) };
        }

        var query = request.RequestUri.Query.TrimStart('?').Split('&').Select(x => x.Split('=')).ToDictionary(x => x[0], x => x[1]);
        Assert.Equal("false", query["excludeInactive"]);
        var size = int.Parse(query["pageSize"], null);
        var page = record.Projects.Skip((int.Parse(query["pageNumber"], null) - 1) * size).Take(size);
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new JsonArray([.. page.Select(x => new JsonObject { ["uuid"] = x["uuid"]!.DeepClone() })]).ToJsonString()) };
        response.Headers.Add("X-Total-Count", record.Projects.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return response;
    }

    private Task<int> RunAsync(string name)
    {
        var client = new DependencyTrackClient(_client, new Uri("https://hub.example.com/"), "invented-key");
        return AffectedCommand.RunAsync(new VulnerabilitySearch(client, new DependencyTrackHub(client)), name, _output, _error, TestContext.Current.CancellationToken);
    }
}
