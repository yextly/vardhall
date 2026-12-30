using System.Net;
using System.Text;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Settings;
using Yextly.Vardhall.Collector.Uploads;
using Yextly.Vardhall.Collector.Vulnerabilities;

namespace Yextly.Vardhall.Collector.Tests;

public sealed class UploadCommandTests : IDisposable
{
    private readonly TemporaryFolder _folder = new();
    private readonly FakeVardhall _server = new();
    private readonly HttpClient _client;
    private readonly VardhallClient _hub;
    private readonly List<TimeSpan> _waits = [];
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    public UploadCommandTests()
    {
        _client = new HttpClient(_server, disposeHandler: false);
        _hub = new VardhallClient(_client, new Uri("https://hub.example.com/"), "invented-key");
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
    public void OnlyTheSettingsStillGoToDependencyTrackDirectly()
    {
        foreach (var command in new[] { UploadCommand.Create(), LinkCommand.Create(), LinkCommand.CreateUnlink(), AffectedCommand.Create() })
        {
            Assert.Contains(command.Options, x => x.Name == "--hub");
            Assert.DoesNotContain(command.Options, x => x.Name == "--dependency-track");
        }

        // Another meaning would send the settings to the wrong server
        Assert.Contains(ConfigureCommand.Create().Parse(["--hub", "https://vardhall.example.com"]).Errors, x => x.Message.Contains("--dependency-track", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheHubGetsTheFileAndWhatWasSaidAboutIt()
    {
        Assert.Equal(UploadCommand.Done, await RunAsync(isLatest: true, line: " 2.0 "));

        Assert.Equal(Encoding.UTF8.GetBytes(Sbom()), Assert.Single(_server.Uploads));
        Assert.Equal("/api/v1/uploads?name=registry.example.com%2Fweb%2Fshop&version=2.0&latest=true&line=2.0", _server.Requests[0].RequestUri!.PathAndQuery);
        Assert.All(_server.Requests, x => Assert.Equal("Bearer invented-key", x.Headers.Authorization!.ToString()));
        Assert.Contains("registry.example.com/web/shop:2.0, container, 1 components", _output.ToString(), StringComparison.Ordinal);
        Assert.Empty(_waits);
    }

    [Fact]
    public async Task AContainerSaysWhichApplicationsAreInside()
    {
        _server.Notes = ["A note"];

        // The same one twice is one
        Assert.Equal(UploadCommand.Done, await RunAsync(contains: ["applications/shop-cart/3.1.0", "Applications/Shop-Cart/3.1.0", "applications/tools/reports/1.0%2Fbeta"]));

        Assert.Equal(
            "/api/v1/uploads?name=registry.example.com%2Fweb%2Fshop&version=2.0&latest=false&contains=applications%2Fshop-cart%2F3.1.0&contains=applications%2Ftools%2Freports%2F1.0%252Fbeta",
            _server.Requests[0].RequestUri!.PathAndQuery);
        Assert.EndsWith($"A note{_output.NewLine}", _output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("container", "shop-cart/3.1.0", "A path starts with")]
    [InlineData("container", "applications/shop-cart", "has no version")]
    [InlineData("container", "applications/shop-cart/", "is not one application")]
    [InlineData("container", "containers/registry.example.com/web/shop/1.4.0", "is not one application")]
    [InlineData("container", "applications/shop-cart%0A/3.1.0", "cannot have control characters")]
    [InlineData("container", "applications/shop-cart/3.1.0 ", "or start or end with a space")]
    [InlineData("application", "applications/shop-cart/3.1.0", "Only the SBOM of a container")]
    public async Task AWrongApplicationInsideIsRejected(string type, string path, string expected)
    {
        Assert.Equal(UploadCommand.Failed, await RunAsync(Sbom(type), contains: ["applications/a/1", path]));

        Assert.Empty(_server.Requests);
        Assert.Contains(expected, _error.ToString(), StringComparison.Ordinal);
    }

    /// <summary>A terminal would obey them.</summary>
    [Theory]
    [InlineData("Only the SBOM of a container", """{ "bomFormat": "CycloneDX", "metadata": { "component": { "type": "x\u001b" } }, "components": [{}] }""")]
    [InlineData("not valid CycloneDX", """{ "bomFormat": "CycloneDX", "metadata": { "x\u001b": 1, "x\u001b": 2 }, "components": [{}] }""")]
    public async Task NoMessageHasControlCharactersOfTheFile(string expected, string content)
    {
        Assert.Equal(UploadCommand.Failed, await RunAsync(content, contains: ["applications/a/1"]));

        Assert.Contains(expected, _error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain('\u001b', _error.ToString());
    }

    /// <summary>The first one is no JSON, and the reader repeats what it found.</summary>
    [Theory]
    [InlineData("invalid JSON literal", "{ \"a\": t\u001b[31mred, \"b\": 1 }")]
    [InlineData("cannot be read", """{ "bomFormat": "CycloneDX", "x\u001b": 1, "x\u001b": 2, "components": [{}] }""")]
    [InlineData("not valid CycloneDX", """{ "bomFormat": "CycloneDX", "metadata": { "component": { "type": "platform", "purl": "pkg:k8s/k8s.io%2Fkubernetes@1.35.6" } }, "components": [{ "type": "library", "name": "x", "y\u001b": 1, "y\u001b": 2 }] }""")]
    [InlineData("The version of Kubernetes", """{ "bomFormat": "CycloneDX", "metadata": { "component": { "type": "platform", "purl": "pkg:k8s/k8s.io%2Fkubernetes@1.35.6-x\u001b" } }, "components": [{ "type": "library", "name": "x" }] }""")]
    public async Task NoMessageAboutAnUnreadableFileHasItsControlCharacters(string expected, string content)
    {
        Assert.Equal(UploadCommand.Failed, await RunAsync(content));

        Assert.Contains(expected, _error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain('\u001b', _error.ToString());
    }

    [Fact]
    public async Task TheMessageAfterAnUploadHasNoControlCharactersOfTheFile()
    {
        Assert.Equal(UploadCommand.Done, await RunAsync("""{ "bomFormat": "CycloneDX", "metadata": { "component": { "type": "x\u001b" } }, "components": [{ "type": "library", "name": "x" }] }"""));

        Assert.Contains("Uploaded", _output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain('\u001b', _output.ToString());
    }

    [Fact]
    public async Task TheApplicationsInsideHaveToFitInAnAddress()
    {
        Assert.Equal(UploadCommand.Failed, await RunAsync(contains: [.. Enumerable.Range(0, 300).Select(x => $"applications/application-{x}/1.0")]));

        Assert.Empty(_server.Requests);
        Assert.Contains("List them in a bundle instead.", _error.ToString(), StringComparison.Ordinal);

        // As many short ones as are accepted. A server refuses a first line above 8192 bytes
        var count = Enumerable.Range(1, 400).Last(x => IsAccepted(Paths(x)));
        Assert.Equal(UploadCommand.Done, await RunAsync(contains: Paths(count)));
        Assert.InRange(_server.Requests[0].RequestUri!.PathAndQuery.Length, 5000, 7500);

        static string[] Paths(int count) => [.. Enumerable.Range(0, count).Select(x => $"applications/a-{x}/1.0")];
        static bool IsAccepted(string[] paths)
        {
            try
            {
                return SbomUpload.Create(Encoding.UTF8.GetBytes(Sbom()), "registry.example.com/web/shop", "1.4.0", false, null, paths).Contents.Count == 1;
            }
            catch (CollectionException)
            {
                return false;
            }
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge)]
    [InlineData(HttpStatusCode.UnprocessableEntity)]
    [InlineData(HttpStatusCode.FailedDependency)]
    [InlineData(HttpStatusCode.Found)]
    public async Task ARefusalIsNotRepeated(HttpStatusCode status)
    {
        _server.Override = _ => new HttpResponseMessage(status);

        Assert.Equal(UploadCommand.Failed, await RunAsync());

        Assert.Single(_server.Requests);
        Assert.Empty(_waits);
        Assert.DoesNotContain("invented-key", _error.ToString(), StringComparison.Ordinal);
        Assert.Equal(status == HttpStatusCode.UnprocessableEntity, _error.ToString().Contains("empty entry", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "does not accept the key")]
    [InlineData(HttpStatusCode.Forbidden, "is not for this")]
    [InlineData(HttpStatusCode.FailedDependency, "Something is wrong")]
    public async Task AFailureSaysWhatToDo(HttpStatusCode status, string expected)
    {
        _server.Override = _ => FakeVardhall.Refuse(status, "Something\nis wrong");

        Assert.Equal(UploadCommand.Failed, await RunAsync());

        Assert.Contains(expected, _error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARefusedSbomShowsTheReasonAndTheEntryLeftBehind(bool isLatest)
    {
        _server.Override = _ => FakeVardhall.Refuse(HttpStatusCode.UnprocessableEntity, "The schema is wrong");

        Assert.Equal(UploadCommand.Failed, await RunAsync(isLatest: isLatest));

        Assert.Contains("The schema is wrong", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains("empty entry", _error.ToString(), StringComparison.Ordinal);
        Assert.Equal(isLatest, _error.ToString().Contains("counts as the latest build", StringComparison.Ordinal));
    }

    [Fact]
    public async Task APageOfAProxyIsNotShown()
    {
        _server.Override = _ => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("<html>Blocked</html>") };

        Assert.Equal(UploadCommand.Failed, await RunAsync());

        Assert.DoesNotContain("html", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains("403", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFileOverTheLimitIsNotSent()
    {
        _folder.Write("sbom.json", new byte[SbomUpload.MaximumSize + 1]);

        Assert.Equal(UploadCommand.Failed, await UploadCommand.RunAsync(_hub, new FileInfo(_folder.GetPath("sbom.json")), "a", "1", false, null, [], WaitAsync, _output, _error, TestContext.Current.CancellationToken));

        Assert.Empty(_server.Requests);
        Assert.Contains("larger than 100 MB", _error.ToString(), StringComparison.Ordinal);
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

    [Fact]
    public async Task ItWaitsForTheEndOfTheImport()
    {
        SetStates(ImportState.Running, ImportState.Running, ImportState.Running, ImportState.Completed);

        Assert.Equal(UploadCommand.Done, await RunAsync());

        Assert.Equal(3, _waits.Count);
    }

    [Fact]
    public async Task AFailedImportIsAFailure()
    {
        SetStates(ImportState.Running, ImportState.Failed);

        Assert.Equal(UploadCommand.Failed, await RunAsync());

        Assert.Contains("could not import it", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains("empty entry", _error.ToString(), StringComparison.Ordinal);
        Assert.Empty(_output.ToString());
    }

    [Fact]
    public async Task AnImportThatDoesNotEndIsAFailure()
    {
        SetStates(ImportState.Running);

        Assert.Equal(UploadCommand.Failed, await RunAsync());

        Assert.Equal(UploadCommand.MaximumChecks, _waits.Count);
        Assert.Contains("has not imported it yet", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AShortFailureWhileWaitingIsForgiven()
    {
        SetStates(ImportState.Running, ImportState.Completed);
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
        SetStates(ImportState.Running);
        using var source = new CancellationTokenSource();
        _folder.Write("sbom.json", Sbom());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => UploadCommand.RunAsync(
            _hub,
            new FileInfo(_folder.GetPath("sbom.json")),
            EnvironmentFile.Shop,
            "2.0",
            false,
            null,
            [],
            (_, token) =>
            {
                source.Cancel();
                return Task.FromCanceled(token);
            },
            _output,
            _error,
            source.Token));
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
    [InlineData("""{ "id": 5 }""")]
    [InlineData("null")]
    [InlineData("<html>")]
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
    [InlineData("sha256:244fd47e")]
    [InlineData("2.0 beta")]
    [InlineData("-2.0")]
    [InlineData("")]
    public async Task AContainerVersionThatIsNoTagIsRejected(string version)
    {
        await AssertRejectedAsync(Sbom(), EnvironmentFile.Shop, version);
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
        Assert.Contains("vardhall link --from", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AMissingFileIsRejected()
    {
        Assert.Equal(UploadCommand.Failed, await UploadCommand.RunAsync(_hub, new FileInfo(_folder.GetPath("missing.json")), "a", "1", false, null, [], WaitAsync, _output, _error, TestContext.Current.CancellationToken));
        Assert.Empty(_server.Requests);
    }

    [Theory]
    [InlineData("https://hub.example.com")]
    [InlineData("hub.example.com")]
    public async Task TheCommandLineIsUnderstoodAndNothingRunsWithoutAKeyOrAProperAddress(string hub)
    {
        Assert.True(string.IsNullOrEmpty(Environment.GetEnvironmentVariable(VardhallConnection.KeyVariable)));
        var result = UploadCommand.Create().Parse(["--sbom", "a.json", "--name", "a", "--version", "1", "--latest", "--line", "1.4", "--contains", "applications/a/1", "--contains", "applications/b/1", "--hub", hub]);

        Assert.Empty(result.Errors);
        Assert.Equal(UploadCommand.Failed, await result.InvokeAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    private static string Sbom(string type = "container") =>
        $$"""{ "bomFormat": "CycloneDX", "specVersion": "1.6", "metadata": { "component": { "type": "{{type}}", "name": "other" } }, "components": [{ "type": "library", "name": "a" }] }""";

    private void SetStates(params ImportState[] states)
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

    private Task<int> RunAsync(string? content = null, string name = EnvironmentFile.Shop, string version = "2.0", bool isLatest = false, string? line = null, params string[] contains)
    {
        _folder.Write("sbom.json", content ?? Sbom());
        return UploadCommand.RunAsync(_hub, new FileInfo(_folder.GetPath("sbom.json")), name, version, isLatest, line, contains, WaitAsync, _output, _error, TestContext.Current.CancellationToken);
    }

    private Task WaitAsync(TimeSpan time, CancellationToken cancellationToken)
    {
        _waits.Add(time);
        return Task.CompletedTask;
    }
}
