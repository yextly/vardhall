using System.Net;
using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.Tests;
using Yextly.Vardhall.Collector.Vulnerabilities;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>"vardhall affected" through the hub and the plugin, up to a fake Dependency-Track.</summary>
public sealed class AffectedCommandTests : IAsyncLifetime
{
    private const string Cve = "CVE-2026-1000";
    private const string Ghsa = "GHSA-aaaa-bbbb-cccc";

    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();
    private CommandHost _host = null!;

    private FakeDependencyTrack Server => _host.Hub.Server;

    public async ValueTask InitializeAsync() => _host = await CommandHost.StartAsync();

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        _output.Dispose();
        _error.Dispose();
    }

    [Theory]
    [InlineData(Cve)]
    [InlineData(Ghsa)]
    [InlineData(" cve-2026-1000 ")]
    public async Task TheBuildsAreFoundUnderAnyName(string name)
    {
        var shop = Server.Add(EnvironmentFile.Shop, "1.0", tags: ["env:cluster-a/quillfern/test", "env:cluster-a", "reviewed"]);
        Server.Add(EnvironmentFile.Shop, "2.0", tags: "env:cluster-b");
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
        var shop = Server.Add(EnvironmentFile.Shop, "1.0");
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
        var shop = Server.Add(EnvironmentFile.Shop, "1.0");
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
        var application = Server.Add("shop-service", "1.0");
        application["classifier"] = "APPLICATION";
        Record("NVD", Cve, null, application);

        Assert.Equal(AffectedCommand.Done, await RunAsync(Cve));

        Assert.Contains("shop-service:1.0: in no known container, so where it runs is not known", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnApplicationIsListedWithItsEnvironmentsAndBundles()
    {
        var application = Server.Add("shop-service", "1.0", tags: "env:cluster-b");
        application["classifier"] = "APPLICATION";
        application["lastBomImport"] = 1;
        Server.AddBundle("suite", "7.0", (EnvironmentFile.Shop, "2.0", [("Shop-Service", "1.0")]));
        Server.AddBundle("suite", "7.1", (EnvironmentFile.Shop, "2.1", [("shop-service", "1.0")]));
        Server.AddBundle("suite", "6.0", (EnvironmentFile.Shop, "1.0", [("shop-service", "1.0")]))["active"] = false;
        Server.AddBundle("suite", "8.0", (EnvironmentFile.Shop, "3.0", [("shop-service", "2.0")]));
        Record("NVD", Cve, null, application);

        Assert.Equal(AffectedCommand.Done, await RunAsync(Cve));

        Assert.Contains($"shop-service:1.0: cluster-b (delivered by suite:7.0, suite:7.1){Environment.NewLine}", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnApplicationOfABundleThatNobodyRunsIsNotInUse()
    {
        var application = Server.Add("shop-service", "1.0");
        application["classifier"] = "APPLICATION";
        application["lastBomImport"] = 1;
        Server.AddBundle("suite", "7.0", (EnvironmentFile.Shop, "2.0", [("shop-service", "1.0")]));
        Record("NVD", Cve, null, application);

        Assert.Equal(AffectedCommand.Done, await RunAsync(Cve));

        Assert.Contains("shop-service:1.0: in no container marked as in use (delivered by suite:7.0)", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnApplicationUploadedAfterTheLastMarkIsInUseWhereItsContainerIs()
    {
        var application = Server.Add("shop-service", "1.0");
        application["classifier"] = "APPLICATION";
        application["lastBomImport"] = 1;
        Server.Add(EnvironmentFile.Shop, "2.0", tags: ["env:cluster-b", "line:2"]);
        Server.Add(EnvironmentFile.Shop, "1.0", tags: "env:cluster-c");
        Server.AddBundle("suite", "7.0", (EnvironmentFile.Shop, "2.0", [("shop-service", "1.0")]));
        Record("NVD", Cve, null, application);

        Assert.Equal(AffectedCommand.Done, await RunAsync(Cve));

        Assert.Contains("shop-service:1.0: cluster-b (delivered by suite:7.0)", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("1 builds, 1 environments: cluster-b", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("outside of the containers", _output.ToString(), StringComparison.Ordinal);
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
        Record(source, "X-1", null, Server.Add(EnvironmentFile.Shop, "1.0"));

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
        Record("INTERNAL", "X-1", null, Server.Add(EnvironmentFile.Shop, "1.0"));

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
        _host.Hub.Override = x => x.RequestUri!.AbsolutePath.EndsWith($"NVD/vuln/{Cve}", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$"""{ "vulnId": "{{Cve}}", "aliases": {{aliases}} }""") }
            : null;

        Assert.Equal(AffectedCommand.Failed, await RunAsync(Cve));
        Assert.Empty(_output.ToString());
    }

    [Fact]
    public async Task AWrongAddressIsAFailureAndNotAnUnknownNumber()
    {
        _host.Hub.Override = _ => new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("<html>Not found</html>") };

        Assert.Equal(AffectedCommand.Failed, await RunAsync(Cve));
    }

    [Fact]
    public async Task ANumberInLowerCaseIsFoundToo()
    {
        Record("OSV", "MAL-2026-1", null, Server.Add(EnvironmentFile.Shop, "1.0"));

        Assert.Equal(AffectedCommand.Done, await RunAsync("mal-2026-1"));
        Assert.Contains("1 builds", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ObsoleteBuildsAreMentionedButNotCountedAsActive()
    {
        Record("NVD", Cve, null, Server.Add(EnvironmentFile.Shop, "1.0", active: false));

        Assert.Equal(AffectedCommand.Done, await RunAsync(Cve));

        Assert.Contains("no active build", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains($"1 obsolete builds contain it too: {EnvironmentFile.Shop}:1.0", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("Not included: vulnerabilities that somebody suppressed", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AllPagesOfTheProjectsAreRead()
    {
        Record("NVD", Cve, null, [.. Enumerable.Range(1, 101).Select(x => Server.Add(EnvironmentFile.Shop, $"{x}.0"))]);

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
    [InlineData(HttpStatusCode.Forbidden, "VIEW_PORTFOLIO")]
    [InlineData(HttpStatusCode.InternalServerError, "error 500")]
    public async Task ASearchThatStopsHalfwayShowsNoResult(HttpStatusCode status, string reason)
    {
        var shop = Server.Add(EnvironmentFile.Shop, "1.0");
        Record("NVD", Cve, new JsonObject { ["ghsaId"] = Ghsa }, shop);
        _host.Hub.Override = x => x.RequestUri!.AbsolutePath.Contains($"GITHUB/vuln/{Ghsa}", StringComparison.Ordinal) ? new HttpResponseMessage(status) : null;

        Assert.Equal(AffectedCommand.Failed, await RunAsync(Cve));

        Assert.Empty(_output.ToString());
        Assert.Contains(reason, _error.ToString(), StringComparison.Ordinal);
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
        _host.Hub.Override = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) };

        Assert.Equal(AffectedCommand.Failed, await RunAsync(Cve));
    }

    [Fact]
    public async Task ANumberCannotReachAnotherAddressOfTheHub()
    {
        Assert.Equal(AffectedCommand.Unknown, await RunAsync("../../project?x="));

        Assert.All(_host.Hub.Paths, x => Assert.StartsWith("/v1/vulnerability/source/", x, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnEmptyNumberIsRejected()
    {
        Assert.Equal(AffectedCommand.Failed, await RunAsync(" "));
        Assert.Empty(_host.Hub.Paths);
    }

    [Fact]
    public async Task TheCommandLineIsUnderstoodAndNothingRunsWithoutAKey()
    {
        Assert.True(string.IsNullOrEmpty(Environment.GetEnvironmentVariable(VardhallConnection.KeyVariable)));
        var result = AffectedCommand.Create().Parse([Cve, "--hub", "https://hub.example.com"]);

        Assert.Empty(result.Errors);
        Assert.Equal(AffectedCommand.Failed, await result.InvokeAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    private void Record(string source, string name, JsonObject? alias, params JsonObject[] projects) =>
        _host.Hub.Vulnerabilities[$"{source}/{name}"] = (alias == null ? [] : new JsonArray(alias), [.. projects]);

    private Task<int> RunAsync(string name) => AffectedCommand.RunAsync(_host.CreateClient(), name, _output, _error, TestContext.Current.CancellationToken);
}
