using System.Net;
using System.Text;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Settings;
using Yextly.Vardhall.Collector.Uploads;
using Yextly.Vardhall.Collector.Vulnerabilities;

namespace Yextly.Vardhall.Collector.Tests;

public sealed class UploadCommandTests : IDisposable
{
    private readonly TemporaryFolder _folder = new();
    private readonly FakeDependencyTrack _server = new();
    private readonly HttpClient _client;
    private readonly DependencyTrackHub _hub;
    private readonly List<TimeSpan> _waits = [];
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    public UploadCommandTests()
    {
        _client = new HttpClient(_server, disposeHandler: false);
        _hub = new DependencyTrackHub(new DependencyTrackClient(_client, new Uri("https://hub.example.com/"), "invented-key"));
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
    public void TheOptionForVardhallItselfIsNotTakenForDependencyTrack()
    {
        foreach (var command in new[] { UploadCommand.Create(), MarkCommand.Create(), AffectedCommand.Create(), ConfigureCommand.Create() })
        {
            Assert.Contains(command.Parse(["--hub", "https://vardhall.example.com"]).Errors, x => x.Message.Contains("--dependency-track", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task TheNewestBuildTakesTheMarkFromTheEarlierOne()
    {
        var earlier = _server.Add(EnvironmentFile.Shop, "1.0", latest: true);

        Assert.Equal(UploadCommand.Done, await RunAsync(isLatest: true));

        Assert.False(earlier["isLatest"]!.GetValue<bool>());
        Assert.True(_server.Projects[1]["isLatest"]!.GetValue<bool>());
        Assert.Equal((EnvironmentFile.Shop, "2.0"), (_server.Projects[1]["name"]!.GetValue<string>(), _server.Projects[1]["version"]!.GetValue<string>()));
        Assert.Equal(Encoding.UTF8.GetBytes(Sbom()), Assert.Single(_server.Uploads));
        Assert.Contains("registry.example.com/web/shop:2.0, container, 1 components", _output.ToString(), StringComparison.Ordinal);
        Assert.Empty(_waits);
    }

    [Fact]
    public async Task ABuildIsNotTheNewestUnlessSaid()
    {
        var earlier = _server.Add(EnvironmentFile.Shop, "3.0", latest: true);

        Assert.Equal(UploadCommand.Done, await RunAsync());

        Assert.True(earlier["isLatest"]!.GetValue<bool>());
        Assert.False(_server.Projects[1]["isLatest"]!.GetValue<bool>());
    }

    [Fact]
    public async Task ANewBuildGetsTheTagOfItsLine()
    {
        Assert.Equal(UploadCommand.Done, await RunAsync(line: " 2.0 "));

        Assert.Equal(["line:2.0"], FakeDependencyTrack.GetTags(Assert.Single(_server.Projects)));
    }

    [Fact]
    public async Task ARepeatedUploadKeepsTheTagsOfTheBuild()
    {
        var build = _server.Add(EnvironmentFile.Shop, "2.0", tags: ["line:2.0", "env:test", "prune"]);

        Assert.Equal(UploadCommand.Done, await RunAsync(line: "2.0"));

        Assert.Single(_server.Uploads);
        Assert.Equal(["line:2.0", "env:test", "prune"], FakeDependencyTrack.GetTags(build));
    }

    [Theory]
    [InlineData("")]
    [InlineData("2.0,prune")]
    [InlineData("2.0 beta")]
    [InlineData("line:2.0")]
    public async Task ALineThatIsNoSimpleNameIsRejected(string line)
    {
        Assert.Equal(UploadCommand.Failed, await RunAsync(line: line));

        Assert.Empty(_server.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task AnUploadDisturbedByAnotherOneIsRepeated(HttpStatusCode status)
    {
        _server.Override = _ => _server.Requests.Count < 3 ? new HttpResponseMessage(status) : null;

        Assert.Equal(UploadCommand.Done, await RunAsync());

        Assert.Single(_server.Uploads);
        Assert.Equal(2, _waits.Count);
        Assert.InRange(_waits[0].TotalSeconds, 0.5, 1.5);
        Assert.InRange(_waits[1].TotalSeconds, 1, 3);
    }

    [Fact]
    public async Task AnUnreachableHubIsTriedAFewTimesOnly()
    {
        _server.Override = _ => throw new HttpRequestException("no such host");

        Assert.Equal(UploadCommand.Failed, await RunAsync());

        Assert.Equal(UploadCommand.MaximumAttempts, _server.Requests.Count);
        Assert.Contains("no such host", _error.ToString(), StringComparison.Ordinal);
        Assert.Empty(_output.ToString());
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge)]
    [InlineData(HttpStatusCode.Found)]
    public async Task ARefusalIsNotRepeated(HttpStatusCode status)
    {
        _server.Override = _ => new HttpResponseMessage(status);

        Assert.Equal(UploadCommand.Failed, await RunAsync());

        Assert.Single(_server.Requests);
        Assert.Empty(_waits);
        Assert.DoesNotContain("invented-key", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnInvalidSbomShowsTheReasonAndTheEntryLeftBehind()
    {
        _server.Override = _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{ "title": "Invalid", "detail": "Schema validation failed", "errors": ["$.components[0]: name\nis missing"] }"""),
        };

        Assert.Equal(UploadCommand.Failed, await RunAsync());

        Assert.Single(_server.Requests);
        Assert.Contains("Schema validation failed $.components[0]: name is missing", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains("empty entry", _error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<html>Bad gateway</html>", "html")]
    [InlineData("[]", "[]")]
    public async Task AnAnswerWithoutAReasonIsNotShown(string content, string hidden)
    {
        _server.Override = _ => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent(content) };

        Assert.Equal(UploadCommand.Failed, await RunAsync());

        Assert.DoesNotContain(hidden, _error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("no access")]
    [InlineData("""{ "detail": "a", "detail": "b" }""")]
    [InlineData("""{ "invented": [{ "line": 1 }] }""")]
    public async Task AReasonInAnUnknownFormIsShownAsItIs(string content)
    {
        _server.Override = _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent(content) };
            response.Content.Headers.ContentType!.CharSet = "invented";
            return response;
        };

        Assert.Equal(UploadCommand.Failed, await RunAsync());

        Assert.Contains(content, _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALongReasonIsCut()
    {
        _server.Override = _ => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent(new string('x', 100_000)) };

        Assert.Equal(UploadCommand.Failed, await RunAsync());

        Assert.InRange(_error.ToString().Length, 500, 1000);
    }

    [Fact]
    public async Task ItWaitsForTheEndOfTheImport()
    {
        SetStates(null, "PENDING", "RUNNING", "COMPLETED");

        Assert.Equal(UploadCommand.Done, await RunAsync());

        Assert.Equal(3, _waits.Count);
    }

    [Fact]
    public async Task AFailedImportIsAFailure()
    {
        SetStates("RUNNING", "FAILED");

        Assert.Equal(UploadCommand.Failed, await RunAsync());

        Assert.Contains("could not import it", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains("empty entry", _error.ToString(), StringComparison.Ordinal);
        Assert.Empty(_output.ToString());
    }

    [Theory]
    [InlineData("RUNNING")]
    [InlineData(null)]
    public async Task AnImportThatDoesNotEndIsAFailure(string? state)
    {
        SetStates(state);

        Assert.Equal(UploadCommand.Failed, await RunAsync());

        Assert.Equal(UploadCommand.MaximumChecks, _waits.Count);
        Assert.Contains("has not imported it yet", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AShortFailureWhileWaitingIsForgiven()
    {
        SetStates("RUNNING", "COMPLETED");
        _server.Override = _ => _server.Requests.Count is 2 or 3 ? new HttpResponseMessage(HttpStatusCode.BadGateway) : null;

        Assert.Equal(UploadCommand.Done, await RunAsync());

        Assert.Single(_server.Uploads);
    }

    [Fact]
    public async Task ACheckWithoutAnAnswerIsRepeated()
    {
        _server.Override = _ => _server.Requests.Count is 2 or 3 ? throw new TaskCanceledException() : null;

        Assert.Equal(UploadCommand.Done, await RunAsync());

        Assert.Equal(4, _server.Requests.Count);
        Assert.Contains("does not answer", Assert.Single(_error.ToString().Trim().Split('\n')), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheUserCanStopTheWait()
    {
        SetStates("RUNNING");
        using var source = new CancellationTokenSource();
        _folder.Write("sbom.json", Sbom());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => UploadCommand.RunAsync(
            _hub,
            new FileInfo(_folder.GetPath("sbom.json")),
            EnvironmentFile.Shop,
            "2.0",
            false,
            null,
            (_, token) =>
            {
                source.Cancel();
                return Task.FromCanceled(token);
            },
            _output,
            _error,
            source.Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFileThatIsTooLargeLeavesAnEmptyEntry(bool isLatest)
    {
        _server.Override = _ => new HttpResponseMessage(HttpStatusCode.RequestEntityTooLarge);

        Assert.Equal(UploadCommand.Failed, await RunAsync(isLatest: isLatest));

        Assert.Contains("empty entry", _error.ToString(), StringComparison.Ordinal);
        Assert.Equal(isLatest, _error.ToString().Contains("counts as the latest build", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnUntrustedCertificateIsNotTriedAgain()
    {
        _server.Override = _ => throw new HttpRequestException(HttpRequestError.SecureConnectionError, "not trusted");

        Assert.Equal(UploadCommand.Failed, await RunAsync());

        Assert.Single(_server.Requests);
    }

    [Fact]
    public async Task AFileWithAByteOrderMarkIsAccepted()
    {
        Assert.Equal(UploadCommand.Done, await RunAsync("\uFEFF" + Sbom()));
    }

    [Theory]
    [InlineData("https://user:invented-password@hub.example.com")]
    [InlineData("https://hub.example.com/?a=invented-password")]
    [InlineData("https://hub.example.com/#invented-password")]
    public void AnAddressThatCouldShowAPasswordIsRejected(string address)
    {
        var problem = Assert.Throws<HubException>(() => DependencyTrackConnection.Open(address));

        Assert.DoesNotContain("invented-password", problem.Message, StringComparison.Ordinal);
        Assert.Contains("cannot have", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARefusalWhileWaitingIsAFailure()
    {
        _server.Override = x => x.Method == HttpMethod.Get ? new HttpResponseMessage(HttpStatusCode.Forbidden) : null;

        Assert.Equal(UploadCommand.Failed, await RunAsync());

        Assert.Equal(2, _server.Requests.Count);
        Assert.Contains("accepted the SBOM, but", _error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "token": 5 }""")]
    [InlineData("<html>")]
    [InlineData("""{ "token": "a", "token": "b" }""")]
    public async Task AnUnexpectedAnswerIsAFailureThatIsNotRepeated(string content)
    {
        _server.Override = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) };

        Assert.Equal(UploadCommand.Failed, await RunAsync());

        Assert.Single(_server.Requests);
        Assert.Contains("Is this", _error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("shop")]
    [InlineData("web/shop")]
    [InlineData("registry.example.com")]
    [InlineData("registry.example.com/")]
    [InlineData("registry.example.com/web/shop:2.0")]
    [InlineData("registry.example.com/web/shop@sha256")]
    [InlineData("https://registry.example.com/web/shop")]
    [InlineData("registry.example.com/web//shop")]
    [InlineData(" ")]
    public async Task AContainerNameThatNoEnvironmentCanMatchIsRejected(string name)
    {
        await AssertRejectedAsync(Sbom(), name, "2.0");
    }

    [Theory]
    [InlineData("localhost/shop", "localhost/shop")]
    [InlineData("registry:5000/shop", "registry:5000/shop")]
    [InlineData(" Registry.Example.com/Web/Shop ", "registry.example.com/web/shop")]
    [InlineData("registry.example.com/a_b/c__d/e-f.g", "registry.example.com/a_b/c__d/e-f.g")]
    public async Task AContainerNameIsStoredInLowerCase(string name, string stored)
    {
        Assert.Equal(UploadCommand.Done, await RunAsync(name: name));

        Assert.Equal(stored, Assert.Single(_server.Projects)["name"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("sha256:244fd47e")]
    [InlineData("2.0 beta")]
    [InlineData("-2.0")]
    [InlineData("")]
    public async Task AContainerVersionThatIsNoTagIsRejected(string version)
    {
        await AssertRejectedAsync(Sbom(), EnvironmentFile.Shop, version);
    }

    [Fact]
    public async Task AnApplicationKeepsItsNameAsItIs()
    {
        Assert.Equal(UploadCommand.Done, await RunAsync(Sbom("application"), "Shop Service", "2.0+build.7"));

        var project = Assert.Single(_server.Projects);
        Assert.Equal(("Shop Service", "2.0+build.7"), (project["name"]!.GetValue<string>(), project["version"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{ "bomFormat": "SPDX" }""")]
    [InlineData("""{ "bomFormat": "CycloneDX", "components": [{}] }""")]
    [InlineData("""{ "bomFormat": "CycloneDX", "metadata": { "component": { "type": 5 } }, "components": [{}] }""")]
    [InlineData("""{ "bomFormat": "CycloneDX", "metadata": 5, "components": [{}] }""")]
    [InlineData("""{ "bomFormat": "CycloneDX", "metadata": { "component": { "type": "container" } } }""")]
    [InlineData("""{ "bomFormat": "CycloneDX", "metadata": { "component": { "type": "container" } }, "components": [] }""")]
    [InlineData("""{ "bomFormat": "CycloneDX", "metadata": {}, "metadata": {}, "components": [{}] }""")]
    public async Task AFileThatWouldLookSafeIsRejected(string content)
    {
        await AssertRejectedAsync(content, EnvironmentFile.Shop, "2.0");
    }

    [Fact]
    public async Task AnEnvironmentIsRejected()
    {
        await AssertRejectedAsync(EnvironmentFile.Create("cluster-a", null, (EnvironmentFile.Shop, "2.0")).ToJsonString(), "cluster-a", "1");
        Assert.Contains("vardhall mark", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AMissingFileIsRejected()
    {
        Assert.Equal(UploadCommand.Failed, await UploadCommand.RunAsync(_hub, new FileInfo(_folder.GetPath("missing.json")), "a", "1", false, null, WaitAsync, _output, _error, TestContext.Current.CancellationToken));
        Assert.Empty(_server.Requests);
    }

    [Theory]
    [InlineData("https://hub.example.com")]
    [InlineData("hub.example.com")]
    public async Task TheCommandLineIsUnderstoodAndNothingRunsWithoutAKeyOrAProperAddress(string hub)
    {
        Assert.True(string.IsNullOrEmpty(Environment.GetEnvironmentVariable(DependencyTrackConnection.KeyVariable)));
        var result = UploadCommand.Create().Parse(["--sbom", "a.json", "--name", "a", "--version", "1", "--latest", "--line", "1.4", "--dependency-track", hub]);

        Assert.Empty(result.Errors);
        Assert.Equal(UploadCommand.Failed, await result.InvokeAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    private static string Sbom(string type = "container") =>
        $$"""{ "bomFormat": "CycloneDX", "specVersion": "1.6", "metadata": { "component": { "type": "{{type}}", "name": "other" } }, "components": [{ "type": "library", "name": "a" }] }""";

    private void SetStates(params string?[] states)
    {
        _server.ImportStates.Clear();
        foreach (var state in states)
        {
            _server.ImportStates.Enqueue(state);
        }
    }

    private async Task AssertRejectedAsync(string content, string name, string version)
    {
        Assert.Equal(UploadCommand.Failed, await RunAsync(content, name, version).ConfigureAwait(false));
        Assert.Empty(_server.Requests);
        Assert.StartsWith("Nothing was uploaded.", _error.ToString(), StringComparison.Ordinal);
    }

    private Task<int> RunAsync(string? content = null, string name = EnvironmentFile.Shop, string version = "2.0", bool isLatest = false, string? line = null)
    {
        _folder.Write("sbom.json", content ?? Sbom());
        return UploadCommand.RunAsync(_hub, new FileInfo(_folder.GetPath("sbom.json")), name, version, isLatest, line, WaitAsync, _output, _error, TestContext.Current.CancellationToken);
    }

    private Task WaitAsync(TimeSpan time, CancellationToken cancellationToken)
    {
        _waits.Add(time);
        return Task.CompletedTask;
    }
}
