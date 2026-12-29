using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Hub.Rules;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>Rules that come from files, and the file that they go to.</summary>
public sealed class RuleFileTests : IAsyncLifetime
{
    private const string Kernel = "pkg:deb/ubuntu/linux-libc-dev@6.8";
    private const string Quiet = """{ "effect": "SetAside", "highestSeverity": "Medium", "componentNames": ["linux-*"], "isEverywhere": true }""";
    private const string Urgent = """{ "effect": "Urgent", "componentNames": ["linux-*"], "isEverywhere": true }""";

    private readonly string _folder = Directory.CreateTempSubdirectory("vardhall-rules-").FullName;
    private SignInHost _host = null!;
    private Visitor _administrator = null!;

    public async ValueTask InitializeAsync()
    {
        Write("rules.json", Rule("Kernel", Quiet));
        _host = await SignInHost.StartAsync("--rules-directory", _folder);
        (_administrator, _) = await _host.SignInFirstAsync();
        await RunAsync();
    }

    public async ValueTask DisposeAsync()
    {
        // Null when there is no database, and the test was skipped
        await (_host?.DisposeAsync() ?? ValueTask.CompletedTask);
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public async Task TheRulesAreTheOnesInTheFiles()
    {
        await CreateAsync("By hand");
        Write("rules.json", Rule("Kernel", Quiet, reason: "Another reason"), Rule("Second", Urgent));
        Write("more.json", Rule("Third", Quiet));
        await RunAsync();

        var rules = await GetRulesAsync();
        Assert.Equal([("By hand", null), ("Kernel", "rules.json"), ("Second", "rules.json"), ("Third", "more.json")], rules.Select(x => (x.Name, x.File)));
        Assert.Equal(("Another reason", "Vardhall", CheckMode.Count), (rules[1].Reason, rules[1].ChangedBy, rules[1].Mode));

        File.Delete(Path.Combine(_folder, "more.json"));
        Write("rules.json");
        await RunAsync();
        // Another file can still come, because they can be copied one after the other
        Assert.Equal(4, (await GetRulesAsync()).Count);
        await RunAsync();

        // What a person wrote stays
        Assert.Equal(["By hand"], (await GetRulesAsync()).Select(x => x.Name));
        var log = await GetLogAsync();
        Assert.Equal(["Deleted a rule", "Deleted a rule", "Deleted a rule"], log.Take(3).Select(x => x.Action));
        Assert.All(log.Take(3), x => Assert.Equal(("Vardhall", true, false), (x.Actor, x.Before != null, x.After != null)));
    }

    [Fact]
    public async Task TheSameFilesChangeNothing()
    {
        var rule = Assert.Single(await GetRulesAsync());
        var lines = (await GetLogAsync()).Count;

        await RunAsync();

        Assert.Equal((rule.Version, rule.ChangedAt), (Assert.Single(await GetRulesAsync()).Version, rule.ChangedAt));
        Assert.Equal(lines, (await GetLogAsync()).Count);
    }

    /// <summary>A rule that is missing could be the one that says what is urgent. So nothing changes until all of it can be read.</summary>
    [Theory]
    [InlineData("nothing")]
    [InlineData("no directory")]
    [InlineData("a directory")]
    [InlineData("""{ "format": 1, "rules": [""")]
    [InlineData("""{ "format": 2, "rules": [] }""")]
    [InlineData("""{ "rules": [] }""")]
    [InlineData("""{ "format": 1 }""")]
    [InlineData("""{ "format": 1, "rules": [null] }""")]
    [InlineData("""{ "format": 1, "rules": [], "more": 1 }""")]
    [InlineData("null")]
    [InlineData("""{ "format": 1, "rules": [{ "name": "x", "reason": "x", "mode": "Sometimes", "rule": $ }] }""")]
    [InlineData("""{ "format": 1, "rules": [{ "name": "x", "reason": "x", "mode": 2, "rule": $ }] }""")]
    [InlineData("""{ "format": 1, "rules": [{ "name": "x", "reason": "x", "mode": "On, Off", "rule": $ }] }""")]
    [InlineData("""{ "format": 1, "rules": [{ "name": "x", "rule": $ }] }""")]
    [InlineData("""{ "format": 1, "rules": [{ "name": "x", "reason": " ", "rule": $ }] }""")]
    [InlineData("""{ "format": 1, "rules": [{ "name": "x", "reason": "x", "rule": $ }, { "name": "x ", "reason": "y", "rule": $ }] }""")]
    [InlineData("""{ "format": 1, "rules": [{ "name": "x", "reason": "x", "rule": { "effect": "SetAside", "highestSeverity": "Medium", "isEverywhere": true } }] }""")]
    public async Task FilesThatCannotBeUsedChangeNothingAndThePagesSayIt(string content)
    {
        AddFinding();
        Write("rules.json", Rule("Kernel", Quiet, "On"));
        await RunAsync();
        if (content == "no directory")
        {
            Directory.Delete(_folder, recursive: true);
        }
        else if (content == "a directory")
        {
            // As Docker makes it when a file that it should mount is missing
            Directory.CreateDirectory(Path.Combine(_folder, "other.json"));
        }
        else if (content == "nothing")
        {
            // As a volume that is not there
            File.Delete(Path.Combine(_folder, "rules.json"));
        }
        else
        {
            await File.WriteAllTextAsync(Path.Combine(_folder, "second.json"), content.Replace("$", Quiet, StringComparison.Ordinal), TestContext.Current.CancellationToken);
        }

        await RunAsync();
        await RunAsync();

        var rule = Assert.Single(await GetRulesAsync());
        Assert.Equal(("Kernel", CheckMode.On), (rule.Name, rule.Mode));
        var overview = await _administrator.GetAsync<Answer<Overview>>("GET", "api/overview");
        Assert.Contains("The rules could not be read from their files. Those of the last time still count.", overview.Problems);
        Assert.NotEmpty(overview.Details);
        Assert.Single(_host.Lines, x => x.Contains("The rules were not read from their files", StringComparison.Ordinal));

        Directory.CreateDirectory(_folder);
        if (Directory.Exists(Path.Combine(_folder, "other.json")))
        {
            Directory.Delete(Path.Combine(_folder, "other.json"));
        }

        File.Delete(Path.Combine(_folder, "second.json"));
        Write("rules.json");
        await RunAsync();
        await RunAsync();
        Assert.Empty(await GetRulesAsync());
        Assert.Empty((await _administrator.GetAsync<Answer<Overview>>("GET", "api/overview")).Problems);
    }

    [Fact]
    public async Task ThePageCannotChangeWhatAFileSays()
    {
        var rule = Assert.Single(await GetRulesAsync());

        Assert.Equal(HttpStatusCode.Conflict, (await _administrator.SendAsync("PUT", $"api/rules/own/{rule.Id}", new OwnRuleRequest { Name = "x", Reason = "x", Scope = rule.Scope!, Version = rule.Version })).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await _administrator.SendAsync("DELETE", $"api/rules/own/{rule.Id}?version={rule.Version}")).Status);
        Assert.Equal(rule.Version, Assert.Single(await GetRulesAsync()).Version);
    }

    /// <summary>An older version lets people rename a rule from a file.</summary>
    [Fact]
    public async Task OfTwoRulesWithTheSameNameTheOneThatIsOnStays()
    {
        Write("rules.json", Rule("Kernel", Quiet), Rule("Second", Quiet, "On"));
        await RunAsync();
        var isOn = (await GetRulesAsync()).Single(x => x.IsOn).Id;
        await ExecuteAsync("""UPDATE own_rules SET "Name" = 'Kernel'""");

        Write("rules.json", Rule("Kernel", Quiet, "On"));
        await RunAsync();
        await RunAsync();

        Assert.Equal(isOn, Assert.Single(await GetRulesAsync()).Id);
    }

    [Fact]
    public async Task TheLogSaysWhatAFileDidWithTheMode()
    {
        foreach (var mode in (string[])["On", "Off", "Count"])
        {
            Write("rules.json", Rule("Kernel", Quiet, mode));
            await RunAsync();
        }

        Assert.Equal(["Set a rule to only count", "Turned off a rule", "Turned on a rule"], (await GetLogAsync()).Take(3).Select(x => x.Action));
    }

    [Fact]
    public async Task ThereIsAMaximumOfFiles()
    {
        for (var i = 0; i < 200; i++)
        {
            Write($"{i}.json");
        }

        await RunAsync();

        Assert.Contains((await _administrator.GetAsync<Answer<Overview>>("GET", "api/overview")).Details, x => x.Contains("There are 201 files", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheFileDecidesWhetherARuleIsOn()
    {
        AddFinding();
        Write("rules.json", Rule("Kernel", Quiet, "On"));
        await RunAsync();

        var rule = Assert.Single(await GetRulesAsync());
        Assert.Equal(CheckMode.On, rule.Mode);
        Assert.Equal(1, (await GetFindingsAsync()).SetAside);
        Assert.Equal(HttpStatusCode.Conflict, await SetAsync(rule, CheckMode.Off));

        // It stays on with other conditions, because the file says it for both
        Write("rules.json", Rule("Kernel", Urgent, "On"));
        await RunAsync();
        Assert.Equal(CheckMode.On, Assert.Single(await GetRulesAsync()).Mode);
        Assert.Equal(0, (await GetFindingsAsync()).SetAside);

        // Nobody said that it is on
        Write("rules.json", Rule("Kernel", Quiet));
        await RunAsync();
        Assert.Equal(CheckMode.Count, Assert.Single(await GetRulesAsync()).Mode);
        Assert.Equal(0, (await GetFindingsAsync()).SetAside);
    }

    /// <summary>A newer version wrote it. The files are the ones of this version again.</summary>
    [Theory]
    [InlineData("\"Scope\" = '{ \"effect\": \"Urgent\", \"new\": 1 }', \"Mode\" = 'On'")]
    [InlineData("\"Mode\" = 'Sometimes'")]
    public async Task ARuleThatCannotBeReadIsAsItsFileSaysAgain(string change)
    {
        await ExecuteAsync($"UPDATE own_rules SET {change}");
        var rule = Assert.Single(await GetRulesAsync());
        Assert.Equal((true, false), (rule.IsOn, (rule.Scope != null) && (rule.Mode != null)));

        await RunAsync();

        rule = Assert.Single(await GetRulesAsync());
        Assert.Equal((CheckMode.Count, RuleEffect.SetAside), (rule.Mode, rule.Scope!.Effect));
    }

    /// <summary>A copy is not always done when Vardhall looks.</summary>
    [Fact]
    public async Task ARuleThatMovesToAnotherFileStaysOn()
    {
        AddFinding();
        Write("rules.json", Rule("Kernel", Quiet, "On"));
        await RunAsync();
        Write("rules.json");
        await RunAsync();
        Assert.Equal(1, (await GetFindingsAsync()).SetAside);
        Write("other.json", Rule("Kernel", Quiet, "On"));
        await RunAsync();

        var rule = Assert.Single(await GetRulesAsync());
        Assert.Equal((CheckMode.On, "other.json"), (rule.Mode, rule.File));
    }

    /// <summary>Otherwise the files would undo what somebody did in between.</summary>
    [Fact]
    public async Task ARuleThatSomebodyChangedWithoutTheDirectoryIsNotFromAFileAnyMore()
    {
        await RestartAsync();
        var rule = Assert.Single(await GetRulesAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await _administrator.SendAsync("PUT", $"api/rules/own/{rule.Id}", new OwnRuleRequest { Name = "Mine", Reason = "x", Scope = rule.Scope!, Version = rule.Version })).Status);

        await RestartAsync("--rules-directory", _folder);
        await RunAsync();
        await RunAsync();

        Assert.Equal([("Kernel", "rules.json"), ("Mine", null)], (await GetRulesAsync()).Select(x => (x.Name, x.File)));
    }

    [Fact]
    public async Task TheHubLooksAtTheFilesByItself()
    {
        Write("rules.json", Rule("Kernel", Quiet, reason: "Read at the start"));
        await _host.RestartAsync("--rules-directory", _folder);
        _administrator = CreateAgain();

        for (var i = 0; (i < 100) && ((await GetRulesAsync())[0].Reason != "Read at the start"); i++)
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        Assert.Equal("Read at the start", Assert.Single(await GetRulesAsync()).Reason);
    }

    [Fact]
    public async Task OnlyAnAdministratorSeesWhereTheDirectoryIs()
    {
        var (viewer, _, _) = await _host.AddAsync(_administrator, "vera", Role.Viewer);
        Directory.Delete(_folder, recursive: true);
        await RunAsync();

        var (_, body) = await viewer.SendAsync("GET", "api/overview");

        Assert.Contains("could not be read from their files", body, StringComparison.Ordinal);
        Assert.DoesNotContain(Path.GetFileName(_folder), body, StringComparison.Ordinal);
        Assert.Contains(Path.GetFileName(_folder), (await _administrator.SendAsync("GET", "api/overview")).Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(KeyPurpose.Read, HttpStatusCode.OK)]
    [InlineData(KeyPurpose.Upload, HttpStatusCode.Forbidden)]
    public async Task AKeyOfAProgramNeverImports(KeyPurpose purpose, HttpStatusCode export)
    {
        var key = await _administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest("program", purpose, new DateOnly(2026, 6, 1)));
        var program = _host.CreateVisitor();
        program.Key = key.Key;

        Assert.Equal(export, (await program.SendAsync("GET", "api/rules/own/file")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(program, "{}")).Status);
    }

    [Fact]
    public async Task AFileThatIsTooLargeIsRefused()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("api/rules/own/file", UriKind.Relative)) { Content = new ByteArrayContent(new byte[RuleFileReader.MaximumSize + 1]) };
        request.Headers.Add("Cookie", $"{SessionService.CookieName}={_administrator.Cookie}");
        request.Headers.Add(SignInApi.RequestHeader, "1");
        // Otherwise the hub closes the connection while the content is still sent
        request.Headers.ExpectContinue = true;
        using var handler = new SocketsHttpHandler { Expect100ContinueTimeout = TimeSpan.FromMinutes(1), UseCookies = false };
        using var client = new HttpClient(handler) { BaseAddress = _host.Client.BaseAddress };
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);

        await File.WriteAllTextAsync(Path.Combine(_folder, "large.json"), new string(' ', RuleFileReader.MaximumSize), TestContext.Current.CancellationToken);
        await RunAsync();
        Assert.Contains((await _administrator.GetAsync<Answer<Overview>>("GET", "api/overview")).Details, x => x.Contains("larger than 10 MB", StringComparison.Ordinal));
    }

    /// <summary>Nothing would change them any more, so people can.</summary>
    [Fact]
    public async Task WithoutTheDirectoryItsRulesBelongToThePeople()
    {
        await RestartAsync();
        await RunAsync();

        var rule = Assert.Single(await GetRulesAsync());
        Assert.Null(rule.File);
        Assert.Equal(HttpStatusCode.NoContent, (await _administrator.SendAsync("DELETE", $"api/rules/own/{rule.Id}?version={rule.Version}")).Status);
    }

    [Fact]
    public async Task ARuleInAFileCanHaveEnded()
    {
        Write("rules.json", Rule("Kernel", Quiet.Replace("\"isEverywhere\"", "\"lastDay\": \"2020-01-01\", \"isEverywhere\"", StringComparison.Ordinal)), Rule("Second", Quiet));
        await RunAsync();

        Assert.Equal([true, false], (await GetRulesAsync()).Select(x => x.HasEnded));
    }

    [Fact]
    public async Task ThereIsAMaximumWithTheRulesOfThePeople()
    {
        await CreateAsync("By hand");
        Write("rules.json", [.. Enumerable.Range(0, 200).Select(x => Rule($"Rule {x}", Quiet))]);
        await RunAsync();

        Assert.Equal(["By hand", "Kernel"], (await GetRulesAsync()).Select(x => x.Name));
        Assert.Contains((await _administrator.GetAsync<Answer<Overview>>("GET", "api/overview")).Details, x => x.Contains("There can be 200 rules.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheExportCanBeImportedAndOnlyCountsThen()
    {
        await CreateAsync("By hand", "è \"quoted\"\nsecond line");
        await TurnOnAsync("By hand");
        var (status, file) = await _administrator.SendAsync("GET", "api/rules/own/file");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["On", "Count"], JsonNode.Parse(file)!["rules"]!.AsArray().Select(x => (string?)x!["mode"]));

        // All of them are there already
        Assert.Equal(new RuleImport(0, 2), await ImportAsync(file));
        var rule = (await GetRulesAsync())[0];
        Assert.Equal(HttpStatusCode.NoContent, (await _administrator.SendAsync("DELETE", $"api/rules/own/{rule.Id}?version={rule.Version}")).Status);
        Assert.Equal(new RuleImport(1, 1), await ImportAsync(file));

        var imported = (await GetRulesAsync())[0];
        Assert.Equal(("By hand", rule.Reason, CheckMode.Count, "admin", null), (imported.Name, imported.Reason, imported.Mode, imported.ChangedBy, imported.File));
        Assert.Equivalent(rule.Scope, imported.Scope, strict: true);
    }

    [Fact]
    public async Task AnImportWithAMistakeAddsNothing()
    {
        var file = $$"""{ "format": 1, "rules": [{{Rule("Good", Quiet)}}, {{Rule("Bad", """{ "effect": "SetAside", "highestSeverity": "Medium", "isEverywhere": true }""")}}] }""";

        var (status, body) = await PostAsync(_administrator, file);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("Rule 2", body, StringComparison.Ordinal);
        Assert.Single(await GetRulesAsync());
    }

    [Fact]
    public async Task AViewerCanSaveTheFileAndImportsNothing()
    {
        var (viewer, _, _) = await _host.AddAsync(_administrator, "vera", Role.Viewer);
        var (status, file) = await viewer.SendAsync("GET", "api/rules/own/file");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(viewer, file)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _host.CreateVisitor().SendAsync("GET", "api/rules/own/file")).Status);
    }

    /// <summary>Otherwise the hub would not start any more after somebody lowered the limit on the page.</summary>
    [Fact]
    public async Task ALowerLimitDoesNotStopAFileThatWasRightBefore()
    {
        const string Scope = """{ "effect": "SetAside", "highestSeverity": "Medium", "componentNames": ["linux-*"], "likelihoodBelowPercent": 15, "isEverywhere": true }""";
        Write("rules.json", Rule("Kernel", Scope));

        await RestartAsync("--rules-directory", _folder);

        Assert.Equal(15, Assert.Single(await GetRulesAsync()).Scope!.LikelihoodBelowPercent);
        // The same for a file that somebody saved before
        Assert.Equal(new RuleImport(1, 0), await ImportAsync($$"""{ "format": 1, "rules": [{{Rule("Other", Scope)}}] }"""));
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(_administrator, $$"""{ "format": 1, "rules": [{{Rule("Third", Scope.Replace("15", "20", StringComparison.Ordinal))}}] }""")).Status);
    }

    private Task ExecuteAsync(string statement) => _host.UseAsync(x => x.GetRequiredService<VardhallDbContext>().Database.ExecuteSqlRawAsync(statement.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal), TestContext.Current.CancellationToken));

    // The client of a visitor ends with the host. The session is in the database
    private async Task RestartAsync(params string[] options)
    {
        await _host.RestartAsync(options).ConfigureAwait(false);
        _administrator = CreateAgain();
        // The hub looks by itself now. Without waiting, it could use the old files after the test wrote new ones
        await RunAsync().ConfigureAwait(false);
    }

    private Visitor CreateAgain()
    {
        var visitor = _host.CreateVisitor();
        visitor.Cookie = _administrator.Cookie;
        return visitor;
    }

    private Task RunAsync() => _host.Services.GetRequiredService<RuleFileWatch>().RunOnceAsync(TestContext.Current.CancellationToken);

    private static string Rule(string name, string rule, string? mode = null, string reason = "Because") =>
        $$"""{ "name": "{{name}}", "reason": "{{reason}}", {{(mode == null ? "" : $"\"mode\": \"{mode}\", ")}}"rule": {{rule}} }""";

    private void Write(string name, params string[] rules) => File.WriteAllText(Path.Combine(_folder, name), $$"""{ "format": 1, "rules": [{{string.Join(", ", rules)}}] }""");

    private void AddFinding()
    {
        var build = _host.Hub.AddBuild("APPLICATION", "Orders", "1", tags: "env:test");
        _host.Hub.AddFinding(build, _host.Hub.AddComponent(build, "linux-libc-dev", "6.8", Kernel), "CVE-2026-1", "LOW", likelihood: 0.001);
    }

    private async Task CreateAsync(string name, string reason = "Because") =>
        Assert.Equal(HttpStatusCode.NoContent, (await _administrator.SendAsync("POST", "api/rules/own", new OwnRuleRequest { Name = name, Reason = reason, Scope = RuleJson.Read(Quiet)! })).Status);

    private async Task TurnOnAsync(string name) => Assert.Equal(HttpStatusCode.NoContent, await SetAsync((await GetRulesAsync()).Single(x => x.Name == name), CheckMode.On));

    private async Task<HttpStatusCode> SetAsync(OwnRuleInfo rule, CheckMode mode) => (await _administrator.SendAsync("PUT", $"api/rules/own/{rule.Id}/mode", new OwnRuleChange(mode, rule.Version))).Status;

    private static async Task<(HttpStatusCode Status, string Body)> PostAsync(Visitor visitor, string file)
    {
        using var content = new StringContent(file, Encoding.UTF8, "application/json");
        return await visitor.SendAsync("POST", "api/rules/own/file", content).ConfigureAwait(false);
    }

    private async Task<RuleImport> ImportAsync(string file)
    {
        using var content = new StringContent(file, Encoding.UTF8, "application/json");
        return await _administrator.GetAsync<RuleImport>("POST", "api/rules/own/file", content).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<OwnRuleInfo>> GetRulesAsync() => (await _administrator.GetAsync<Answer<IReadOnlyList<OwnRuleInfo>>>("GET", "api/rules/own")).Content;

    private async Task<FindingList> GetFindingsAsync() => (await _administrator.GetAsync<Answer<FindingList>>("GET", "api/vulnerabilities")).Content;

    private async Task<List<AuditLine>> GetLogAsync() => [.. (await _administrator.GetAsync<AuditPage>("GET", "api/audit")).Lines.Where(x => x.Action.Contains("a rule", StringComparison.Ordinal))];
}
