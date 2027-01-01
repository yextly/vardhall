using System.Net;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Vulnerabilities;

namespace Yextly.Vardhall.Collector.Tests;

/// <summary>What "vardhall link" and "vardhall affected" say when the hub is not there. With the hub they are tested in the tests of the hub.</summary>
public sealed class VardhallClientTests : IDisposable
{
    private readonly TemporaryFolder _folder = new();
    private readonly FakeVardhall _server = new();
    private readonly HttpClient _client;
    private readonly VardhallClient _hub;
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    public VardhallClientTests()
    {
        _client = new HttpClient(_server, disposeHandler: false);
        _hub = new VardhallClient(_client, new Uri("https://hub.example.com/"), "invented-key");
        _folder.Write("a.json", EnvironmentFile.Create("cluster-a", null, (EnvironmentFile.Shop, "2.0")).ToBytes());
    }

    public void Dispose()
    {
        _client.Dispose();
        _server.Dispose();
        _output.Dispose();
        _error.Dispose();
        _folder.Dispose();
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, true)]
    [InlineData(HttpStatusCode.Forbidden, true)]
    [InlineData(HttpStatusCode.FailedDependency, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    [InlineData(HttpStatusCode.InternalServerError, false)]
    [InlineData(HttpStatusCode.BadGateway, false)]
    [InlineData(HttpStatusCode.GatewayTimeout, false)]
    public async Task ALinkSaysWhetherSomethingCanHaveChanged(HttpStatusCode status, bool isUnchanged)
    {
        _server.Override = _ => FakeVardhall.Refuse(status, "A reason.");

        Assert.Equal(LinkCommand.Failed, await LinkAsync());

        Assert.Equal(isUnchanged, _error.ToString().StartsWith("Nothing was changed.", StringComparison.Ordinal));
        Assert.Equal(!isUnchanged, _error.ToString().Contains("may have been saved", StringComparison.Ordinal));
        Assert.Single(_server.Requests);
    }

    /// <summary>It can say this after the hub already changed something.</summary>
    [Fact]
    public async Task AProxyDoesNotKnowWhetherSomethingChanged()
    {
        _server.Override = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("upstream connect error or disconnect/reset before headers") };

        Assert.Equal(LinkCommand.Failed, await LinkAsync());

        Assert.Contains("may have been saved", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALostConnectionIsAFailure()
    {
        _server.Override = _ => throw new HttpRequestException("no such host");

        Assert.Equal(LinkCommand.Failed, await LinkAsync());
        Assert.Contains("may have been saved", _error.ToString(), StringComparison.Ordinal);

        Assert.Equal(LinkCommand.Failed, await LinkAsync(dryRun: true));
        Assert.Contains("Nothing was changed.", _error.ToString(), StringComparison.Ordinal);

        Assert.Equal(AffectedCommand.Failed, await FindAsync());
        Assert.Contains("no such host", _error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<html>")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("""{ "names": null, "builds": [], "obsoleteBuilds": [] }""")]
    public async Task AnUnexpectedAnswerIsAFailureAndNeverAGoodResult(string content)
    {
        _server.Override = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) };

        Assert.Equal(LinkCommand.Failed, await LinkAsync());
        Assert.Equal(AffectedCommand.Failed, await FindAsync());

        Assert.Empty(_output.ToString());
        Assert.DoesNotContain("invented-key", _error.ToString(), StringComparison.Ordinal);
    }

    /// <summary>A list of Kubernetes can have passwords.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyTheNamesOfTheImagesAreSent(bool isComplete)
    {
        var body = "";
        _server.Override = x =>
        {
            body = x.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult();
            return FakeVardhall.Refuse(HttpStatusCode.BadRequest, "A reason.");
        };
        var list = """{ "kind": "Pod", "metadata": { "name": "invented-pod" }, "spec": { "containers": [{ "name": "a", "image": "nginx:1.29", "env": [{ "name": "KEY", "value": "invented-secret" }] }] } }"""u8.ToArray();

        await LinkCommand.RunRunningAsync(_hub, "clusters/cluster-a", [], "-", null, isComplete, null, false, () => new MemoryStream(list), _output, _error, TestContext.Current.CancellationToken);

        Assert.Contains("docker.io/library/nginx", body, StringComparison.Ordinal);
        Assert.DoesNotContain("invented-", body, StringComparison.Ordinal);
    }

    private Task<int> LinkAsync(bool dryRun = false) => LinkCommand.RunAsync(_hub, "clusters/cluster-a", [], new FileInfo(_folder.GetPath("a.json")), null, dryRun, _output, _error, TestContext.Current.CancellationToken);

    private Task<int> FindAsync() => AffectedCommand.RunAsync(_hub, "CVE-2026-1", _output, _error, TestContext.Current.CancellationToken);
}
