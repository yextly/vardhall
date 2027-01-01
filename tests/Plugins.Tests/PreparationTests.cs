using System.Net;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Tests;
using Yextly.Vardhall.DependencyTrackPlugin;
using Yextly.Vardhall.Hub.Tests;

namespace Yextly.Vardhall.Plugins.Tests;

public sealed class PreparationTests : IDisposable
{
    private const string Password = "invented-password-of-the-administrator";
    private const string Settings = """
        {
          "registries": [],
          "extensions": { "vuln-data-source/nvd": { "enabled": true }, "vuln-data-source/osv": { "enabled": true }, "vuln-data-source/github": { "enabled": false } }
        }
        """;

    private readonly TemporaryFolder _folder = new();
    private readonly FakeInstallation _server = new();
    private readonly HttpClient _client;
    private readonly ManualTime _time = new() { Wait = TimeSpan.Zero };
    private readonly StringWriter _log = new();
    private readonly FileInfo _keyFile;

    public PreparationTests()
    {
        _client = new HttpClient(_server, disposeHandler: false);
        _keyFile = new FileInfo(_folder.GetPath("key"));
    }

    public void Dispose()
    {
        _client.Dispose();
        _server.Dispose();
        _log.Dispose();
        _folder.Dispose();
    }

    [Fact]
    public async Task ANewInstallationIsReady()
    {
        await RunAsync();

        Assert.Equal(Password, _server.Password);
        Assert.All(_server.Server.Registries, x => Assert.False(x["enabled"]!.GetValue<bool>()));
        Assert.True(_server.Server.Extensions["vuln-data-source/osv"]["enabled"]!.GetValue<bool>());
        var (team, permissions) = Assert.Single(_server.Teams);
        Assert.Equal(Preparation.TeamName, team["name"]!.GetValue<string>());
        Assert.Equal(["BOM_UPLOAD", "PORTFOLIO_MANAGEMENT_UPDATE", "PROJECT_CREATION_UPLOAD", "SYSTEM_CONFIGURATION_READ", "VIEW_POLICY_VIOLATION", "VIEW_PORTFOLIO", "VIEW_VULNERABILITY"], permissions.Order(StringComparer.Ordinal));
        Assert.Equal(await ReadKeyAsync(), Assert.Single(_server.Keys).Key);
    }

    [Fact]
    public async Task NothingSecretIsInTheLog()
    {
        await RunAsync();
        var key = await ReadKeyAsync();
        _server.Password = "another";
        await Assert.ThrowsAsync<HubException>(RunAsync);

        Assert.DoesNotContain(Password, _log.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(key, _log.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("session", _log.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EachRunReplacesTheKeyAndNothingElse()
    {
        await RunAsync();
        var first = await ReadKeyAsync();
        _server.Teams.Add((new() { ["name"] = "Somebody else", ["uuid"] = "1" }, []));
        _server.Keys.Add("odt_kept-by-somebody", "1");
        _server.Server.Changes.Clear();

        await RunAsync();

        Assert.NotEqual(first, await ReadKeyAsync());
        Assert.Equal(new[] { "odt_kept-by-somebody", await ReadKeyAsync() }.Order(StringComparer.Ordinal), _server.Keys.Keys.Order(StringComparer.Ordinal));
        Assert.Empty(_server.Server.Changes);
        Assert.Single(_server.Requests, x => x == "POST /v2/vuln-data-sources/osv/mirror-runs");
    }

    [Fact]
    public async Task OnlySourcesThatAreOnAndWereNeverLoadedAreLoaded()
    {
        await RunAsync();

        Assert.Equal(["nvd", "osv"], _server.Loaded.Order(StringComparer.Ordinal));
        Assert.DoesNotContain("POST /v2/vuln-data-sources/nvd/mirror-runs", _server.Requests);
    }

    [Fact]
    public async Task ASourceThatStartedByItselfMeanwhileIsNoError()
    {
        _server.Override = x => x == "POST /v2/vuln-data-sources/osv/mirror-runs" ? new HttpResponseMessage(HttpStatusCode.Conflict) : null;

        await RunAsync();

        Assert.True(_keyFile.Exists);
    }

    [Theory]
    [InlineData("POST /v1/user/forceChangePassword")]
    [InlineData("GET /v1/repository")]
    [InlineData("POST /v1/repository")]
    [InlineData("PUT /v2/extension-points/vuln-data-source/extensions/osv/config")]
    [InlineData("POST /v2/vuln-data-sources/osv/mirror-runs")]
    [InlineData("PUT /v1/team")]
    [InlineData("POST /v1/permission/BOM_UPLOAD")]
    [InlineData("PUT /v1/team/")]
    public async Task AfterAStopTheNextRunFinishes(string request)
    {
        await File.WriteAllTextAsync(_keyFile.FullName, "of an earlier run", TestContext.Current.CancellationToken);
        _server.Override = x => x.StartsWith(request, StringComparison.Ordinal) ? new HttpResponseMessage(HttpStatusCode.Forbidden) : null;
        await Assert.ThrowsAsync<HubException>(RunAsync);
        Assert.False(File.Exists(_keyFile.FullName));

        _server.Override = _ => null;
        await RunAsync();

        Assert.Equal(await ReadKeyAsync(), Assert.Single(_server.Keys).Key);
        Assert.Single(_server.Teams);
        Assert.Contains("osv", _server.Loaded);
    }

    [Fact]
    public async Task AnotherPasswordIsExplained()
    {
        _server.Password = "changed by hand";

        var failure = await Assert.ThrowsAsync<HubException>(RunAsync);

        Assert.Contains("Correct the Secret", failure.Message, StringComparison.Ordinal);
        Assert.Equal("changed by hand", _server.Password);
    }

    [Fact]
    public async Task ItWaitsWhileDependencyTrackStarts()
    {
        var refused = 0;
        _server.Override = _ => refused++ switch
        {
            0 => throw new HttpRequestException(HttpRequestError.ConnectionError),
            1 => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            _ => null,
        };

        await RunAsync();

        Assert.True(_keyFile.Exists);
    }

    [Fact]
    public async Task ThePasswordOfAProxyIsNotInTheOutput()
    {
        var isRefused = false;
        _server.Override = _ =>
        {
            if (isRefused)
            {
                return null;
            }

            isRefused = true;
            throw new HttpRequestException(HttpRequestError.ProxyTunnelError, "The proxy tunnel request to proxy 'http://grace:é secret@proxy.example.com:8080/' failed with status code '403'.", null, HttpStatusCode.Forbidden);
        };

        await RunAsync();

        Assert.Contains("The proxy refused the request with the status 403.", _log.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("grace", _log.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData]
    [InlineData("prepar")]
    [InlineData("--dependency-track", "prepare")]
    public void OnlyItsNameStartsIt(params string[] args) => Assert.False(PrepareCommand.IsCommand(args));

    [Theory]
    [InlineData(null)]
    [InlineData(" \n")]
    [InlineData("admin\n")]
    public async Task APasswordThatEverybodyKnowsIsRefused(string? password)
    {
        Environment.SetEnvironmentVariable(PrepareCommand.PasswordVariable, password);

        var result = await PrepareCommand.Create().Parse(["--dependency-track", "http://127.0.0.1:1", "--settings", "none", "--key-file", _keyFile.FullName]).InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(1, result);
    }

    private async Task RunAsync()
    {
        var settings = new FileInfo(_folder.GetPath("settings.json"));
        await File.WriteAllTextAsync(settings.FullName, Settings, TestContext.Current.CancellationToken);
        await new Preparation(_client, new Uri("http://dependency-track.example.com"), Password, _time, _log, _log).RunAsync(settings, _keyFile, TestContext.Current.CancellationToken);
        _keyFile.Refresh();
    }

    private Task<string> ReadKeyAsync() => File.ReadAllTextAsync(_keyFile.FullName, TestContext.Current.CancellationToken);
}
