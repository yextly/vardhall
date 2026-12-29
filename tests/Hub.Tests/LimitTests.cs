using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>Who can change the limits of an instance, and to what.</summary>
public sealed class LimitTests : IAsyncLifetime
{
    private SignInHost _host = null!;
    private Visitor _administrator = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await SignInHost.StartAsync();
        (_administrator, _) = await _host.SignInFirstAsync();
    }

    // Null when there is no database, and the test was skipped
    public ValueTask DisposeAsync() => _host?.DisposeAsync() ?? ValueTask.CompletedTask;

    [Fact]
    public async Task NobodyHasToSetAny()
    {
        var list = await GetAsync();

        Assert.Equal(LimitCatalog.All.Select(x => (x.Name, x.Default)), list.Limits.Select(x => (x.Name, x.Value)));
        Assert.All(list.Limits, x => Assert.Equal((false, null, null), (x.IsLessStrict(x.Value) || x.IsIgnored, x.ChangedBy, x.ChangedAt)));
    }

    [Fact]
    public async Task AChangeStaysAfterARestartAndIsInTheLog()
    {
        await SetAsync((LimitNames.EnvironmentAge, 200), (LimitNames.SupportEndsSoon, 180));

        await RestartAsync();

        var limits = (await GetAsync()).Limits.ToDictionary(x => x.Name);
        Assert.Equal((200, true, "admin"), (limits[LimitNames.EnvironmentAge].Value, limits[LimitNames.EnvironmentAge].IsLessStrict(200), limits[LimitNames.EnvironmentAge].ChangedBy));
        Assert.Equal((180, false), (limits[LimitNames.SupportEndsSoon].Value, limits[LimitNames.SupportEndsSoon].IsLessStrict(180)));
        Assert.Equal(_host.Time.Now, limits[LimitNames.SupportEndsSoon].ChangedAt);
        Assert.Contains(_host.Lines, x => x.Contains("The limit environment-age-days is 200. Its default is 30.", StringComparison.Ordinal));
        Assert.DoesNotContain(_host.Lines, x => x.Contains("The limit short-sbom-percent", StringComparison.Ordinal));
    }

    /// <summary>Such as another copy of Vardhall, or a change whose connection broke before its end.</summary>
    [Fact]
    public async Task AChangeThatNobodySawCountsAfterAMinuteAndTheLastValuesStayWithoutADatabase()
    {
        await _host.Database.ReadAsync<int>("""INSERT INTO limits VALUES ('environment-age-days', 60, 'ada', now()); SELECT 1""");
        Assert.Equal(30, await ReadLimitAsync());

        _host.Time.Now += LimitCache.Lifetime;
        Assert.Equal(60, await ReadLimitAsync());

        await _host.Database.ReadAsync<int>("ALTER TABLE limits RENAME TO limits_away; SELECT 1");
        _host.Time.Now += LimitCache.Lifetime;
        Assert.Equal(60, await ReadLimitAsync());
        Assert.Equal(60, await ReadLimitAsync());
        Assert.Single(_host.Lines, IsWarning);
        _host.Time.Now += LimitCache.Lifetime;
        Assert.Equal(60, await ReadLimitAsync());
        Assert.Equal(2, _host.Lines.Count(IsWarning));

        static bool IsWarning(string line) => line.StartsWith("The limits cannot be read again", StringComparison.Ordinal);

        async Task<int> ReadLimitAsync()
        {
            var days = 0;
            await _host.UseAsync(async x => days = (await x.GetRequiredService<LimitCache>().GetAsync(Token).ConfigureAwait(false)).EnvironmentAge.Days);
            return days;
        }
    }

    [Fact]
    public async Task EachChangeHasItsOwnEntryInTheAuditLog()
    {
        await SetAsync((LimitNames.EnvironmentAge, 60), (LimitNames.ShortSbom, 40));
        await SetAsync((LimitNames.EnvironmentAge, 30), (LimitNames.ShortSbom, 40));

        Assert.Equal(
        [
            ("admin", "Changed a limit", LimitNames.EnvironmentAge, "30 (default)", "60"),
            ("admin", "Changed a limit", LimitNames.ShortSbom, "50 (default)", "40"),
            ("admin", "Set a limit back to its default", LimitNames.EnvironmentAge, "60", "30 (default)"),
        ], await GetEntriesAsync());
        // Set back is the same as never set, so a later version can bring another default
        Assert.Equal(1L, await _host.Database.ReadAsync<long>("SELECT count(*) FROM limits"));
    }

    [Fact]
    public async Task WithoutAnEntryInTheLogNothingIsChanged()
    {
        await _host.Database.ReadAsync<int>("ALTER TABLE audit_entries ADD CONSTRAINT full_disk CHECK (false) NOT VALID; SELECT 1");

        var (status, _) = await SendAsync(_administrator, (await GetAsync()).Version, """{"environment-age-days":60}""");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.All((await GetAsync()).Limits, x => Assert.Equal(x.Default, x.Value));
    }

    [Fact]
    public async Task AWrongValueChangesNothing()
    {
        var version = (await GetAsync()).Version;
        // One host for all of them, because each one takes seconds to start
        foreach (var (limits, reason) in new[]
        {
            ("""{"environment-age-days":60,"enviroment-age-days":60}""", "enviroment-age-days"),
            ("""{"environment-age-days":60,"support-data-age-days":0}""", "support-data-age-days has to be a whole number from 1 to 365."),
            ("""{"environment-age-days":60,"support-data-age-days":366}""", "support-data-age-days has to be a whole number from 1 to 365."),
            ("""{"environment-age-days":60,"support-data-age-days":"week"}""", "support-data-age-days has to be a whole number from 1 to 365."),
            ("""{"environment-age-days":60,"support-data-age-days":"30"}""", "support-data-age-days has to be a whole number from 1 to 365."),
            ("""{"environment-age-days":60,"support-data-age-days":1.5}""", "support-data-age-days has to be a whole number from 1 to 365."),
            ("""{"environment-age-days":60,"support-data-age-days":1e400}""", "support-data-age-days has to be a whole number from 1 to 365."),
            ("""{"environment-age-days":60,"support-data-age-days":null}""", "support-data-age-days has to be a whole number from 1 to 365."),
            ("""{"environment-age-days":60,"environment-age-days":61}""", "says it twice"),
            ("null", "does not know"),
        })
        {
            var (status, body) = await SendAsync(_administrator, version, limits);

            Assert.True(status == HttpStatusCode.BadRequest, $"{limits}: {status} {body}");
            Assert.Contains(reason, body, StringComparison.Ordinal);
            Assert.All((await GetAsync()).Limits, x => Assert.Equal(x.Default, x.Value));
        }
    }

    [Fact]
    public async Task BothEndsOfEachRangeAreAccepted()
    {
        foreach (var get in new Func<LimitDefinition, decimal>[] { x => x.Minimum, x => x.Maximum })
        {
            await SetAsync([.. LimitCatalog.All.Select(x => (x.Name, get(x)))]);

            Assert.Equal(LimitCatalog.All.Select(get), (await GetAsync()).Limits.Select(x => x.Value));
        }
    }

    [Fact]
    public async Task OnlyAnAdministratorChangesThemAndEveryReaderSeesThem()
    {
        var version = (await GetAsync()).Version;
        var (viewer, _, _) = await _host.AddAsync(_administrator, "grace", Role.Viewer);
        var (editor, _, _) = await _host.AddAsync(_administrator, "ada", Role.Editor);
        List<Visitor> others = [viewer, editor];
        foreach (var purpose in Enum.GetValues<KeyPurpose>())
        {
            var key = _host.CreateVisitor();
            key.Key = (await _administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest($"{purpose}", purpose, Today.AddDays(30)))).Key;
            others.Add(key);
            Assert.Equal(purpose == KeyPurpose.Read ? HttpStatusCode.OK : HttpStatusCode.Forbidden, (await key.SendAsync("GET", "api/limits")).Status);
        }

        foreach (var other in others)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(other, version, """{"environment-age-days":60}""")).Status);
        }

        Assert.Equal(30, (await viewer.GetAsync<Answer<LimitList>>("GET", "api/limits")).Content.Limits.Single(x => x.Name == LimitNames.EnvironmentAge).Value);
        Assert.Equal(30, (await editor.GetAsync<Answer<LimitList>>("GET", "api/limits")).Content.Limits.Single(x => x.Name == LimitNames.EnvironmentAge).Value);
    }

    [Fact]
    public async Task TheSecondOfTwoChangesIsRefused()
    {
        var version = (await GetAsync()).Version;

        var answers = await Task.WhenAll(
            SendAsync(_administrator, version, """{"environment-age-days":60}"""),
            SendAsync(_administrator, version, """{"environment-age-days":90}"""));

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Conflict], answers.Select(x => x.Status).Order());
        var value = (await GetAsync()).Limits.Single(x => x.Name == LimitNames.EnvironmentAge).Value;
        Assert.Equal(answers[0].Status == HttpStatusCode.NoContent ? 60 : 90, value);
        Assert.Single(await GetEntriesAsync());
    }

    [Fact]
    public async Task AStoredValueThatDoesNotCountAnyMoreCanBeCorrected()
    {
        await _host.Database.ReadAsync<int>("""INSERT INTO limits VALUES ('environment-age-days', 4000, 'ada', now()), ('from-a-later-version', 1, 'ada', now()); SELECT 1""");
        await RestartAsync();

        var answer = await _administrator.GetAsync<Answer<LimitList>>("GET", "api/limits");
        var limit = answer.Content.Limits.Single(x => x.Name == LimitNames.EnvironmentAge);
        Assert.Equal((30, true), (limit.Value, limit.IsIgnored));
        Assert.Contains("environment-age-days", Assert.Single(answer.Problems), StringComparison.Ordinal);
        Assert.Contains(_host.Lines, x => x.Contains("The stored value of the limit environment-age-days", StringComparison.Ordinal));

        await SetAsync((LimitNames.EnvironmentAge, 30));

        Assert.Empty((await _administrator.GetAsync<Answer<LimitList>>("GET", "api/limits")).Problems);
        Assert.Equal("from-a-later-version", await _host.Database.ReadAsync<string>("SELECT \"Name\" FROM limits"));
    }

    /// <summary>The browser stays signed in.</summary>
    private async Task RestartAsync()
    {
        await _host.RestartAsync().ConfigureAwait(false);
        var cookie = _administrator.Cookie;
        _administrator = _host.CreateVisitor();
        _administrator.Cookie = cookie;
    }

    private DateOnly Today => DateOnly.FromDateTime(_host.Time.Now.UtcDateTime);

    private async Task<LimitList> GetAsync() => (await _administrator.GetAsync<Answer<LimitList>>("GET", "api/limits").ConfigureAwait(false)).Content;

    private async Task SetAsync(params (string Name, decimal Value)[] limits)
    {
        var version = (await GetAsync().ConfigureAwait(false)).Version;
        var (status, body) = await _administrator.SendAsync("PUT", "api/limits", new LimitChange(version, limits.ToDictionary(x => x.Name, x => x.Value))).ConfigureAwait(false);
        Assert.True(status == HttpStatusCode.NoContent, body);
    }

    private static async Task<(HttpStatusCode Status, string Body)> SendAsync(Visitor visitor, string version, string limits)
    {
        using var content = new StringContent($$"""{"version":{{JsonSerializer.Serialize(version)}},"limits":{{limits}}}""", Encoding.UTF8, "application/json");
        return await visitor.SendAsync("PUT", "api/limits", content).ConfigureAwait(false);
    }

    private async Task<List<(string, string, string?, string?, string?)>> GetEntriesAsync()
    {
        List<(string, string, string?, string?, string?)> entries = [];
        await _host.UseAsync(async x => entries = [.. (await x.GetRequiredService<VardhallDbContext>().AuditEntries.AsNoTracking().Where(e => e.Action.Contains("limit")).OrderBy(e => e.Id).ToListAsync(Token).ConfigureAwait(false))
            .Select(e => (e.Actor, e.Action, e.Subject, e.Before, e.After))]).ConfigureAwait(false);
        return entries;
    }
}
