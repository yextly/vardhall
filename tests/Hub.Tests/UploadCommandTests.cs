using System.Net;
using System.Text;
using Yextly.Vardhall.Collector.Tests;
using Yextly.Vardhall.Collector.Uploads;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>"vardhall upload" through the hub and the plugin, up to a fake Dependency-Track.</summary>
public sealed class UploadCommandTests : IAsyncLifetime
{
    private readonly TemporaryFolder _folder = new();
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();
    private CommandHost _host = null!;
    private int _waits;

    private FakeDependencyTrack Server => _host.Hub.Server;

    public async ValueTask InitializeAsync() => _host = await CommandHost.StartAsync();

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        _output.Dispose();
        _error.Dispose();
        _folder.Dispose();
    }

    [Fact]
    public async Task TheNewestBuildTakesTheMarkFromTheEarlierOne()
    {
        var earlier = Server.Add(EnvironmentFile.Shop, "1.0", latest: true);

        Assert.Equal(UploadCommand.Done, await RunAsync(isLatest: true));

        Assert.False(earlier["isLatest"]!.GetValue<bool>());
        Assert.True(Server.Projects[1]["isLatest"]!.GetValue<bool>());
        Assert.Equal((EnvironmentFile.Shop, "2.0"), (Server.Projects[1]["name"]!.GetValue<string>(), Server.Projects[1]["version"]!.GetValue<string>()));
        Assert.Equal(Encoding.UTF8.GetBytes(Sbom()), Assert.Single(Server.Uploads));
        Assert.Contains("registry.example.com/web/shop:2.0, container, 1 components", _output.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, _waits);
    }

    [Fact]
    public async Task ABuildIsNotTheNewestUnlessSaid()
    {
        var earlier = Server.Add(EnvironmentFile.Shop, "3.0", latest: true);

        Assert.Equal(UploadCommand.Done, await RunAsync());

        Assert.True(earlier["isLatest"]!.GetValue<bool>());
        Assert.False(Server.Projects[1]["isLatest"]!.GetValue<bool>());
    }

    [Fact]
    public async Task ANewBuildGetsTheTagOfItsLine()
    {
        Assert.Equal(UploadCommand.Done, await RunAsync(line: " 2.0 "));

        Assert.Equal(["line:2.0"], FakeDependencyTrack.GetTags(Assert.Single(Server.Projects)));
    }

    [Fact]
    public async Task ARepeatedUploadKeepsTheTagsOfTheBuild()
    {
        var build = Server.Add(EnvironmentFile.Shop, "2.0", tags: ["line:2.0", "env:test", "prune"]);

        Assert.Equal(UploadCommand.Done, await RunAsync(line: "2.0"));

        Assert.Single(Server.Uploads);
        Assert.Equal(["line:2.0", "env:test", "prune"], FakeDependencyTrack.GetTags(build));
    }

    [Theory]
    [InlineData("localhost/shop", "localhost/shop")]
    [InlineData("registry:5000/shop", "registry:5000/shop")]
    [InlineData(" Registry.Example.com/Web/Shop ", "registry.example.com/web/shop")]
    [InlineData("registry.example.com/a_b/c__d/e-f.g", "registry.example.com/a_b/c__d/e-f.g")]
    public async Task AContainerNameIsStoredInLowerCase(string name, string stored)
    {
        Assert.Equal(UploadCommand.Done, await RunAsync(name: name));

        Assert.Equal(stored, Assert.Single(Server.Projects)["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task AnApplicationKeepsItsNameAsItIs()
    {
        Assert.Equal(UploadCommand.Done, await RunAsync(Sbom("application"), "Shop Service", "2.0+build.7"));

        var project = Assert.Single(Server.Projects);
        Assert.Equal(("Shop Service", "2.0+build.7"), (project["name"]!.GetValue<string>(), project["version"]!.GetValue<string>()));
    }

    [Fact]
    public async Task ItSucceedsOnlyWhenDependencyTrackHasImportedIt()
    {
        SetStates("PENDING", "RUNNING", "COMPLETED");
        Assert.Equal(UploadCommand.Done, await RunAsync());
        // The hub waited instead
        Assert.Equal(0, _waits);

        SetStates("RUNNING", "FAILED");
        Assert.Equal(UploadCommand.Failed, await RunAsync());
        Assert.Contains("could not import it", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnImportThatDependencyTrackDoesNotKnowIsAFailureAtOnce()
    {
        SetStates((string?)null);

        Assert.Equal(UploadCommand.Failed, await RunAsync());

        Assert.Equal(0, _waits);
        Assert.Contains("There is no upload with this id", _error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task AnUploadThatDependencyTrackDidNotTakeIsRepeated(HttpStatusCode status)
    {
        Server.Override = _ => Server.Requests.Count < 3 ? new HttpResponseMessage(status) : null;

        Assert.Equal(UploadCommand.Done, await RunAsync());

        Assert.Single(Server.Uploads);
        Assert.Equal(2, _waits);
        Assert.Contains($"Attempt 1 of 6: Dependency-Track answered with the error {(int)status}.", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUnreachableDependencyTrackIsTriedAFewTimesOnly()
    {
        Server.Override = _ => throw new HttpRequestException("no such host");

        Assert.Equal(UploadCommand.Failed, await RunAsync());

        Assert.Equal(UploadCommand.MaximumAttempts, Server.Requests.Count);
        Assert.Contains("Dependency-Track cannot be reached", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task APluginThatIsDownIsTriedAFewTimesOnly()
    {
        await _host.Plugin.StopAsync();

        Assert.Equal(UploadCommand.Failed, await RunAsync());

        Assert.Equal(UploadCommand.MaximumAttempts - 1, _waits);
        Assert.Empty(_output.ToString());
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "PROJECT_CREATION_UPLOAD", false)]
    [InlineData(HttpStatusCode.Forbidden, "PROJECT_CREATION_UPLOAD", false)]
    [InlineData(HttpStatusCode.NotFound, "404", false)]
    [InlineData(HttpStatusCode.BadRequest, "Schema validation failed", true)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, "413", true)]
    public async Task ARefusalOfDependencyTrackIsNotRepeated(HttpStatusCode status, string reason, bool leavesAnEntry)
    {
        Server.Override = _ => FakeHub.Refuse(status, """{ "detail": "Schema validation failed" }""");

        Assert.Equal(UploadCommand.Failed, await RunAsync());

        Assert.Single(Server.Requests);
        Assert.Contains(reason, _error.ToString(), StringComparison.Ordinal);
        Assert.Equal(leavesAnEntry, _error.ToString().Contains("empty entry", StringComparison.Ordinal));
        Assert.DoesNotContain("internal.example.com", _error.ToString(), StringComparison.Ordinal);
    }

    private static string Sbom(string type = "container") =>
        $$"""{ "bomFormat": "CycloneDX", "specVersion": "1.6", "metadata": { "component": { "type": "{{type}}", "name": "other" } }, "components": [{ "type": "library", "name": "a" }] }""";

    private void SetStates(params string?[] states)
    {
        Server.ImportStates.Clear();
        foreach (var state in states)
        {
            Server.ImportStates.Enqueue(state);
        }
    }

    private Task<int> RunAsync(string? content = null, string name = EnvironmentFile.Shop, string version = "2.0", bool isLatest = false, string? line = null, params string[] contains)
    {
        _folder.Write("sbom.json", content ?? Sbom());
        return UploadCommand.RunAsync(_host.CreateClient(), new FileInfo(_folder.GetPath("sbom.json")), name, version, isLatest, line, contains, WaitAsync, _output, _error, TestContext.Current.CancellationToken);
    }

    private Task WaitAsync(TimeSpan time, CancellationToken cancellationToken)
    {
        _waits++;
        return Task.CompletedTask;
    }
}
