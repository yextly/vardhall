using System.Net;
using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Settings;

namespace Yextly.Vardhall.Collector.Tests;

public sealed class ConfigureCommandTests : IDisposable
{
    private const string Settings = """
        {
          "registries": [],
          "properties": { "maintenance/days": 7, "maintenance/type": "AGE" },
          "extensions": { "source/osv": { "enabled": true, "ecosystems": ["NuGet", "npm"] } },
          "policies": { "No name": { "state": "WARN", "expression": "component.purl == \"\"" } }
        }
        """;

    private readonly TemporaryFolder _folder = new();
    private readonly FakeHubSettings _server = new();
    private readonly HttpClient _client;
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    public ConfigureCommandTests()
    {
        _client = new HttpClient(_server, disposeHandler: false);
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
    public async Task TheHubGetsTheSettingsAndASecondRunChangesNothing()
    {
        Assert.Equal(ConfigureCommand.Done, await RunAsync(Settings));

        Assert.All(_server.Registries, x => Assert.False(x["enabled"]!.GetValue<bool>()));
        Assert.Equal(("7", "AGE"), (_server.Properties["maintenance/days"], _server.Properties["maintenance/type"]));
        Assert.True(_server.Extensions["source/osv"]["enabled"]!.GetValue<bool>());
        Assert.Equal("""["NuGet","npm"]""", _server.Extensions["source/osv"]["ecosystems"]!.ToJsonString());
        var policy = Assert.Single(_server.Policies);
        Assert.Equal("WARN", policy["violationState"]!.GetValue<string>());
        Assert.Equal("component.purl == \"\"", Assert.Single(policy["policyConditions"]!.AsArray())!["value"]!.GetValue<string>());
        Assert.Contains("maintenance/days: 90 -> 7", _output.ToString(), StringComparison.Ordinal);
        Assert.Equal(["invented-key"], _server.Keys);

        _server.Changes.Clear();
        Assert.Equal(ConfigureCommand.Done, await RunAsync(Settings));
        Assert.Empty(_server.Changes);
        Assert.Contains("already has these settings", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task APropertyThatTheHubListsTwiceStopsIt()
    {
        _server.HasEachPropertyTwice = true;

        Assert.Equal(ConfigureCommand.Failed, await RunAsync(Settings));

        Assert.Contains("lists maintenance/days twice", _error.ToString(), StringComparison.Ordinal);
        Assert.Empty(_server.Changes);
    }

    [Fact]
    public async Task TheRegistriesAreSwitchedOffBeforeAnythingElse()
    {
        await RunAsync(Settings);

        Assert.Equal(["/v1/repository", "/v1/repository"], _server.Changes.Take(2).Select(x => x.Path));
        Assert.DoesNotContain("/v1/repository", _server.Changes.Skip(2).Select(x => x.Path));
    }

    [Fact]
    public async Task WhatTheFileDoesNotNameStaysAsItIs()
    {
        _server.Properties["other/value"] = "kept";
        _server.Policies.Add(new JsonObject { ["uuid"] = "1", ["name"] = "By hand", ["violationState"] = "FAIL" });

        await RunAsync(Settings);

        Assert.Equal("kept", _server.Properties["other/value"]);
        Assert.Equal("https://osv.example.com", _server.Extensions["source/osv"]["url"]!.GetValue<string>());
        Assert.Equal("FAIL", _server.Policies[0]["violationState"]!.GetValue<string>());
        Assert.All(_server.Registries, x => Assert.Equal(("reader", "name-of-a-secret", true), (x["username"]!.GetValue<string>(), x["password"]!.GetValue<string>(), x["authenticationRequired"]!.GetValue<bool>())));
    }

    [Fact]
    public async Task OnlyTheRegistriesNamedAreOn()
    {
        _server.Registries[0]["enabled"] = false;

        Assert.Equal(ConfigureCommand.Done, await RunAsync("""{ "registries": ["npm/npm-public-registry"] }"""));

        Assert.Equal([true, false], _server.Registries.Select(x => x["enabled"]!.GetValue<bool>()));
    }

    [Fact]
    public async Task ADryRunOnlyReads()
    {
        Assert.Equal(ConfigureCommand.Done, await RunAsync(Settings, dryRun: true));

        Assert.Empty(_server.Changes);
        Assert.Contains("6 settings would change", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnotherOrderOfAListIsNoChange()
    {
        Assert.Equal(ConfigureCommand.Done, await RunAsync("""{ "registries": ["npm/npm-public-registry", "nuget/nuget-gallery"], "extensions": { "source/osv": { "ecosystems": ["Go", "npm"] } } }"""));

        Assert.Empty(_server.Changes);
    }

    [Fact]
    public async Task APolicyChangedInTheHubIsBroughtBack()
    {
        await RunAsync(Settings);
        _server.Policies[0]["violationState"] = "INFO";
        _server.Policies[0]["policyConditions"]![0]!["value"] = "true";

        Assert.Equal(ConfigureCommand.Done, await RunAsync(Settings));

        Assert.Equal("WARN", _server.Policies[0]["violationState"]!.GetValue<string>());
        Assert.Equal("component.purl == \"\"", _server.Policies[0]["policyConditions"]![0]!["value"]!.GetValue<string>());
    }

    [Fact]
    public async Task APolicyLeftWithoutItsExpressionIsCompleted()
    {
        _server.Override = x => x.RequestUri!.AbsolutePath.EndsWith("/condition", StringComparison.Ordinal) ? new HttpResponseMessage(HttpStatusCode.BadGateway) : null;
        Assert.Equal(ConfigureCommand.Failed, await RunAsync(Settings));
        Assert.Contains("Stopped after 5 of 6", _error.ToString(), StringComparison.Ordinal);

        _server.Override = _ => null;
        Assert.Equal(ConfigureCommand.Done, await RunAsync(Settings));

        Assert.Single(Assert.Single(_server.Policies)["policyConditions"]!.AsArray());
    }

    [Fact]
    public async Task ARegistryThatTheHubRefusesToChangeDoesNotLeaveTheOthersOn()
    {
        var isFirst = true;
        _server.Override = x =>
        {
            var isRefused = isFirst && (x.Method == HttpMethod.Post);
            isFirst &= !isRefused;
            return isRefused ? new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("The secret could not be found.") } : null;
        };

        Assert.Equal(ConfigureCommand.Failed, await RunAsync(Settings));

        Assert.Equal([true, false], _server.Registries.Select(x => x["enabled"]!.GetValue<bool>()));
        Assert.Contains("Not changed: Registry NPM/npm-public-registry: off.", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains("The secret could not be found.", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains("5 of 6 changes were made", _error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("projects", """[{ "uuid": "2" }]""")]
    [InlineData("tags", """[{ "name": "a" }]""")]
    [InlineData("onlyLatestProjectVersion", "true")]
    public async Task APolicyThatDoesNotCoverAllProjectsIsReported(string name, string value)
    {
        await RunAsync(Settings);
        _server.Policies[0][name] = JsonNode.Parse(value);
        _server.Changes.Clear();

        await AssertNothingChangesAsync(Settings, "does not cover all projects");
    }

    [Fact]
    public async Task TheKindOfAViolationIsBroughtBack()
    {
        await RunAsync(Settings);
        _server.Policies[0]["policyConditions"]![0]!["violationType"] = "SECURITY";

        Assert.Equal(ConfigureCommand.Done, await RunAsync(Settings));

        Assert.Equal("OPERATIONAL", _server.Policies[0]["policyConditions"]![0]!["violationType"]!.GetValue<string>());
    }

    [Fact]
    public async Task ASettingThatIsKnownButNotSetYetIsAdded()
    {
        Assert.Equal(ConfigureCommand.Done, await RunAsync("""{ "registries": [], "extensions": { "source/osv": { "optional": 5 } } }"""));

        Assert.Equal(5, _server.Extensions["source/osv"]["optional"]!.GetValue<int>());
    }

    [Fact]
    public async Task AWrongNameStoredByAnEarlierRunIsStillWrong()
    {
        _server.Extensions["source/osv"]["enabeld"] = false;

        await AssertNothingChangesAsync("""{ "registries": [], "extensions": { "source/osv": { "enabeld": false } } }""", "no setting \"enabeld\"");
    }

    [Fact]
    public async Task APropertyThatTheHubWouldTurnIntoFalseIsRejected()
    {
        _server.Properties["other/flag"] = "true";

        await AssertNothingChangesAsync("""{ "registries": [], "properties": { "other/flag": "yes" } }""", "true or false");
    }

    [Fact]
    public async Task APolicyWithMoreConditionsIsNotTouched()
    {
        _server.Policies.Add(new JsonObject { ["uuid"] = "1", ["name"] = "No name", ["policyConditions"] = new JsonArray(new JsonObject(), new JsonObject()) });

        await AssertNothingChangesAsync(Settings, "changed by hand");
    }

    [Theory]
    [InlineData("""{ "registries": ["npm/invented"] }""", "no registry npm/invented")]
    [InlineData("""{ "registries": [], "properties": { "maintenance/dais": 7 } }""", "no property maintenance/dais")]
    [InlineData("""{ "registries": [], "extensions": { "source/invented": { "enabled": true } } }""", "404")]
    public async Task ANameTheHubDoesNotKnowStopsTheRunBeforeAnyChange(string settings, string message)
    {
        await AssertNothingChangesAsync(settings, message);
    }

    [Theory]
    [InlineData("not json", "cannot be read")]
    [InlineData("[]", "not a JSON object")]
    [InlineData("{}", "\"registries\" is missing")]
    [InlineData("""{ "registries": {} }""", "\"registries\" is missing")]
    [InlineData("""{ "registries": [null] }""", "cannot be read")]
    [InlineData("""{ "registries": ["npm"] }""", "two parts")]
    [InlineData("""{ "registries": [], "registries": [] }""", "cannot be read")]
    [InlineData("""{ "registries": [], "extensions": { "source/osv": { "enabled": false, "enabled": true } } }""", "cannot be read")]
    [InlineData("""{ "registries": [], "properties": { "maintenance/projects.retention.type": "age" } }""", "AGE, VERSIONS")]
    [InlineData("""{ "registries": [], "polices": {} }""", "\"polices\" is not known")]
    [InlineData("""{ "registries": [], "properties": [] }""", "not a JSON object")]
    [InlineData("""{ "registries": [], "properties": { "maintenance/days": null } }""", "has to be a text")]
    [InlineData("""{ "registries": [], "properties": { "maintenance/days": [7] } }""", "has to be a text")]
    [InlineData("""{ "registries": [], "extensions": { "source/osv": true } }""", "not a JSON object")]
    [InlineData("""{ "registries": [], "policies": { "a": { "state": "WARN" } } }""", "needs an expression")]
    [InlineData("""{ "registries": [], "policies": { "a": { "state": "LOUD", "expression": "true" } } }""", "INFO, WARN, FAIL")]
    public async Task AWrongFileIsRejectedBeforeTheHubIsUsed(string settings, string message)
    {
        await AssertNothingChangesAsync(settings, message);
        Assert.Empty(_server.Keys);
    }

    [Theory]
    [InlineData("<html>")]
    [InlineData("{}")]
    [InlineData("[{}]")]
    [InlineData("""[{ "uuid": "1" }]""")]
    public async Task AnUnexpectedAnswerIsAFailureAndNotACrash(string content)
    {
        _server.Override = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) };

        await AssertNothingChangesAsync(Settings, "");
    }

    [Fact]
    public async Task TheSettingsOfTheRepositoryAreValidAndAskNoRegistry()
    {
        var settings = HubSettings.Read(await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "config", "dependency-track.json"), TestContext.Current.CancellationToken));

        Assert.Empty(settings.Registries);
        Assert.Contains(KeyValuePair.Create("maintenance/projects.retention.days", "30"), settings.Properties);
        Assert.Equal(4, settings.Policies.Count);
        // Every ecosystem of the settings has packages
        Assert.Contains("""!["pkg:nuget/","pkg:npm/","pkg:maven/","pkg:pypi/","pkg:golang/","pkg:deb/ubuntu/","pkg:deb/debian/","pkg:apk/alpine/",""", settings.Policies.Single(x => x.Name.EndsWith("for this type", StringComparison.Ordinal)).Expression, StringComparison.Ordinal);
        // In a cluster, these are reported when they are not in the list, because NVD is off
        Assert.Contains("""["pkg:generic/", "pkg:github/kubernetes/kubernetes@", "pkg:github/containerd/containerd@"].exists(""", settings.Policies.Single(x => x.Name.EndsWith("for this type", StringComparison.Ordinal)).Expression, StringComparison.Ordinal);
        Assert.DoesNotContain(settings.Policies, x => x.Expression.Contains(ComparedPackages.Placeholder, StringComparison.Ordinal));
        // The names are how Vardhall finds them again
        Assert.All(settings.Policies, x => Assert.True(x.Name.StartsWith(FindingReader.NotCheckedPolicy, StringComparison.Ordinal) || x.Name.StartsWith(FindingReader.NoPublicSourcePolicy, StringComparison.Ordinal)));
        Assert.Contains(KeyValuePair.Create("telemetry/submission.enabled", "false"), settings.Properties);
        // As OSV writes them. A wrong name stops Dependency-Track 5.2.3 from loading the ones after it
        Assert.Equal("""["NuGet","npm","Maven","PyPI","Go","Ubuntu","Debian","Alpine"]""", settings.Extensions.Single(x => x.Key == "vuln-data-source/osv").Value["ecosystems"]!.ToJsonString());
        // Everything in Dependency-Track 5.2.3 that sends names to others
        Assert.Equal(
            ["vuln-analyzer/checkmarx", "vuln-analyzer/oss-index", "vuln-analyzer/snyk", "vuln-analyzer/trivy", "vuln-analyzer/vuln-db"],
            settings.Extensions.Where(x => x.Key.StartsWith("vuln-analyzer/", StringComparison.Ordinal) && !x.Value["enabled"]!.GetValue<bool>()).Select(x => x.Key));
    }

    /// <summary>Otherwise packages that nobody compared look safe.</summary>
    [Theory]
    [InlineData("""{ "enabled": true, "ecosystems": ["NuGet", "crates.io", "Ubuntu:24.04:LTS", "Ubuntu:22.04:LTS", "Docker Hardened Images", "openEuler", "Android"] }""", new[] { "pkg:nuget/", "pkg:cargo/", "pkg:deb/ubuntu/", "pkg:apk/dhi/", "pkg:deb/dhi/" })]
    [InlineData("""{ "enabled": true, "ecosystems": [] }""", new string[0])]
    [InlineData("""{ "enabled": false }""", new string[0])]
    public void APolicyKnowsWhichPackagesAreCompared(string source, string[] expected)
    {
        var settings = Read(source);

        var expression = Assert.Single(settings.Policies).Expression;
        Assert.StartsWith("!", expression, StringComparison.Ordinal);
        var packages = JsonNode.Parse(expression[1..expression.IndexOf(".exists", StringComparison.Ordinal)])!.AsArray().Select(x => x!.GetValue<string>()).ToList();
        Assert.Equal(expected, packages.Where(x => !x.StartsWith("pkg:github/", StringComparison.Ordinal) && x is not ("pkg:k8s/" or "pkg:oci/" or "pkg:docker/")));
        // These are checked or reported in other ways
        Assert.Equal(expected.Length + 5, packages.Count);
    }

    [Theory]
    // The parts of a cluster are found in NVD only
    [InlineData(""" "vuln-data-source/nvd": { "enabled": false } """, "![\"pkg:npm/\",\"pkg:k8s/\",")]
    [InlineData(""" "vuln-analyzer/internal": { "enabled": false } """, "![\"pkg:k8s/\",")]
    public void WhatIsOffComparesNothing(string other, string expected)
    {
        Assert.StartsWith(expected, Assert.Single(Read("""{ "enabled": true, "ecosystems": ["npm"] }""", $", {other}").Policies).Expression, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "enabled": true }""")]
    // It is off in a new Dependency-Track
    [InlineData("""{ "ecosystems": ["npm"] }""")]
    public void WithoutTheEcosystemsNobodyKnowsWhatIsCompared(string source)
    {
        Assert.Contains("ecosystems", Assert.Throws<CollectionException>(() => Read(source)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheCommandLineIsUnderstoodAndNothingRunsWithoutAKey()
    {
        Assert.True(string.IsNullOrEmpty(Environment.GetEnvironmentVariable(DependencyTrackConnection.KeyVariable)));
        var result = ConfigureCommand.Create().Parse(["--settings", "a.json", "--dependency-track", "https://hub.example.com", "--dry-run"]);

        Assert.Empty(result.Errors);
        Assert.Equal(ConfigureCommand.Failed, await result.InvokeAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    private static HubSettings Read(string source, string others = "") => HubSettings.Read(System.Text.Encoding.UTF8.GetBytes($$"""
        {
          "registries": [],
          "extensions": { "vuln-data-source/osv": {{source}}{{others}} },
          "policies": { "Not checked: x": { "state": "WARN", "expression": "!$COMPARED_PACKAGES.exists(x, component.purl.startsWith(x))" } }
        }
        """));

    private async Task AssertNothingChangesAsync(string settings, string message)
    {
        Assert.Equal(ConfigureCommand.Failed, await RunAsync(settings).ConfigureAwait(false));
        Assert.Empty(_server.Changes);
        Assert.StartsWith("Nothing was changed.", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains(message, _error.ToString(), StringComparison.Ordinal);
    }

    private Task<int> RunAsync(string settings, bool dryRun = false)
    {
        _folder.Write("settings.json", settings);
        var configurator = new HubConfigurator(new DependencyTrackClient(_client, new Uri("https://hub.example.com/"), "invented-key"));
        return ConfigureCommand.RunAsync(configurator, new FileInfo(_folder.GetPath("settings.json")), dryRun, _output, _error, TestContext.Current.CancellationToken);
    }
}
