using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

public sealed class SignInTests
{
    private const string OtherPassword = "copper lantern beside orchard";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EveryAddressIsClosedWithoutASession()
    {
        await using var host = await SignInHost.StartAsync();
        var visitor = host.CreateVisitor();
        var open = new List<string>();

        foreach (var endpoint in host.Services.GetServices<EndpointDataSource>().SelectMany(x => x.Endpoints).OfType<RouteEndpoint>())
        {
            var path = endpoint.RoutePattern.RawText!.Trim('/');
            if (!path.StartsWith("api", StringComparison.Ordinal))
            {
                continue;
            }

            var address = path.Replace("{id:guid}", Guid.NewGuid().ToString(), StringComparison.Ordinal).Replace("{**rest}", "nothing", StringComparison.Ordinal);
            foreach (var method in endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET", "POST"])
            {
                var (status, body) = await visitor.SendAsync(method, address, method is "POST" or "PATCH" ? new LinkUse("x") : null);
                if ((status != HttpStatusCode.Unauthorized) || !body.Contains("Sign in first", StringComparison.Ordinal))
                {
                    open.Add($"{method} {address}");
                }
            }
        }

        Assert.Equal(["GET api/sign-in", "POST api/link", "POST api/sign-in/local"], open.Order(StringComparer.Ordinal));
        Assert.Empty(host.Hub.Paths);
    }

    [Theory]
    [InlineData("/v1/finding", "api/overview", HttpStatusCode.OK)]
    [InlineData("/v1/finding", "api/environment?name=nowhere", HttpStatusCode.NotFound)]
    [InlineData("/v1/finding", "api/plugins", HttpStatusCode.OK)]
    [InlineData("", "api/support", HttpStatusCode.ServiceUnavailable)]
    [InlineData("", "api/overview", HttpStatusCode.ServiceUnavailable)]
    public async Task OnlyAnAdministratorGetsTheCauseOfAProblem(string failing, string address, HttpStatusCode expected)
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        var (viewer, _, _) = await host.AddAsync(administrator, "grace", Role.Viewer);
        var (editor, _, _) = await host.AddAsync(administrator, "ada", Role.Editor);
        var key = host.CreateVisitor();
        key.Key = (await administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest("reports", KeyPurpose.Read, DateOnly.FromDateTime(host.Time.GetUtcNow().UtcDateTime).AddDays(30)))).Key;
        host.Hub.Override = x => x.RequestUri!.AbsolutePath.EndsWith(failing, StringComparison.Ordinal) ? FakeHub.Refuse(HttpStatusCode.Forbidden) : null;

        var (status, body) = await administrator.SendAsync("GET", address);
        Assert.Equal(expected, status);
        Assert.Contains("needs the permission", body, StringComparison.Ordinal);
        Assert.Equal(address == "api/plugins", body.Contains("\"httpStatus\":403", StringComparison.Ordinal));

        foreach (var reader in new[] { viewer, editor, key })
        {
            (status, body) = await reader.SendAsync("GET", address);
            Assert.Equal(expected, status);
            Assert.DoesNotContain("permission", body, StringComparison.Ordinal);
            Assert.DoesNotContain("403", body, StringComparison.Ordinal);
            Assert.DoesNotContain("Plugin container", body, StringComparison.Ordinal);
            Assert.DoesNotContain("\"id\":\"dependency-track\"", body, StringComparison.Ordinal);
            Assert.NotEmpty(body);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("app.css")]
    [InlineData("vulnerabilities")]
    [InlineData("health")]
    [InlineData("alive")]
    public async Task TheFilesOfThePagesAndTheHealthAreOpen(string address)
    {
        await using var host = await SignInHost.StartAsync();

        Assert.Equal(HttpStatusCode.OK, (await host.CreateVisitor().SendAsync("GET", address)).Status);
        Assert.Empty(host.Hub.Paths);
    }

    [Fact]
    public async Task TheFirstSignInOpensOnlyTheSetUp()
    {
        await using var host = await SignInHost.StartAsync();
        var visitor = host.CreateVisitor();

        var answer = await visitor.GetAsync<SignInAnswer>("POST", "api/sign-in/local", new PasswordSignIn("admin", host.FirstPassword, null));

        Assert.Equal(SignInStep.SetUp, answer.Step);
        Assert.Equal(HttpStatusCode.Forbidden, await visitor.ReadAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.SendAsync("GET", "api/accounts")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.SendAsync("GET", "api/session")).Status);

        var info = await visitor.GetAsync<SetUpInfo>("GET", "api/set-up");
        var app = new AuthenticatorApp(info.Key, host.Time);
        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.SendAsync("POST", "api/set-up", new SetUpRequest(host.FirstPassword, app.GetCode()))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.SendAsync("POST", "api/set-up", new SetUpRequest(SignInHost.Password, null))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.SendAsync("POST", "api/set-up", new SetUpRequest(SignInHost.Password, app.GetWrongCode()))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, await visitor.ReadAsync());

        await visitor.GetAsync<SignInAnswer>("POST", "api/set-up", new SetUpRequest(SignInHost.Password, app.GetCode()));

        Assert.Equal(HttpStatusCode.OK, await visitor.ReadAsync());
        Assert.Equal(Access.GetPermissions(Role.Administrator), (await visitor.GetAsync<SessionInfo>("GET", "api/session")).Permissions);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SignInAsync("admin", host.FirstPassword, null)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SignInAsync("admin", host.FirstPassword, app.GetCode(1))).Status);
    }

    [Fact]
    public async Task InTestModeThePasswordIsEnough()
    {
        await using var host = await SignInHost.StartAsync("--test-mode", "true");
        var visitor = host.CreateVisitor();
        await visitor.SignInAsync("admin", host.FirstPassword, null);
        Assert.False((await visitor.GetAsync<SetUpInfo>("GET", "api/set-up")).NeedsCode);

        await visitor.GetAsync<SignInAnswer>("POST", "api/set-up", new SetUpRequest(SignInHost.Password, null));

        Assert.Equal(HttpStatusCode.OK, await visitor.ReadAsync());
        Assert.Contains((await visitor.GetAsync<AuditPage>("GET", "api/audit")).Lines, x => x.Action == "Chose a password");
        var other = host.CreateVisitor();
        Assert.Equal(HttpStatusCode.OK, (await other.SignInAsync("admin", SignInHost.Password, null)).Status);
        Assert.Equal(HttpStatusCode.OK, await other.ReadAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SignInAsync("admin", "a wrong password of ada", null)).Status);
        Assert.Contains(host.Lines, x => x.Contains("Test mode is on", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WhatAPasswordOpenedEndsTogetherWithTheTestMode()
    {
        await using var host = await SignInHost.StartAsync("--test-mode", "true");
        var visitor = host.CreateVisitor();
        await visitor.SignInAsync("admin", host.FirstPassword, null);
        await visitor.GetAsync<SignInAnswer>("POST", "api/set-up", new SetUpRequest(SignInHost.Password, null));
        Assert.Equal(HttpStatusCode.OK, await visitor.ReadAsync());

        await host.RestartAsync();

        var later = host.CreateVisitor();
        later.Cookie = visitor.Cookie;
        Assert.Equal(HttpStatusCode.Unauthorized, await later.ReadAsync());
        Assert.Equal(SignInStep.SetUp, (await later.GetAsync<SignInAnswer>("POST", "api/sign-in/local", new PasswordSignIn("admin", SignInHost.Password, null))).Step);
        Assert.Equal(HttpStatusCode.Forbidden, await later.ReadAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await later.SendAsync("POST", "api/set-up", new SetUpRequest("another kettle drifts south", null))).Status);
    }

    [Fact]
    public async Task InTestModeAnAuthenticatorAppStillCounts()
    {
        await using var host = await SignInHost.StartAsync();
        var (visitor, app) = await host.SignInFirstAsync();

        await host.RestartAsync("--test-mode", "true");

        var thief = host.CreateVisitor();
        Assert.Equal(HttpStatusCode.Unauthorized, (await thief.SignInAsync("admin", SignInHost.Password, null)).Status);
        Assert.Null(thief.Cookie);
        Assert.Equal(HttpStatusCode.OK, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode())).Status);
        var later = host.CreateVisitor();
        later.Cookie = visitor.Cookie;
        Assert.Equal(HttpStatusCode.OK, await later.ReadAsync());
    }

    [Fact]
    public async Task APersonGetsInWithPasswordAndCode()
    {
        await using var host = await SignInHost.StartAsync();
        var (_, app) = await host.SignInFirstAsync();
        var visitor = host.CreateVisitor();

        var (status, _) = await visitor.SignInAsync(" Admin ", SignInHost.Password, app.GetCode());

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(HttpStatusCode.OK, await visitor.ReadAsync());
        Assert.StartsWith("__Host-vardhall=", visitor.SetCookie, StringComparison.Ordinal);
        Assert.Contains("; secure", visitor.SetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("; httponly", visitor.SetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("; samesite=strict", visitor.SetCookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task APasswordAloneCannotReplaceTheAuthenticatorApp()
    {
        await using var host = await SignInHost.StartAsync();
        var (_, app) = await host.SignInFirstAsync();
        var thief = host.CreateVisitor();

        Assert.Equal(HttpStatusCode.Unauthorized, (await thief.SignInAsync("admin", SignInHost.Password, null)).Status);
        Assert.Null(thief.Cookie);
        Assert.Equal(HttpStatusCode.Unauthorized, (await thief.SendAsync("GET", "api/set-up")).Status);
        Assert.Equal(HttpStatusCode.OK, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode())).Status);
    }

    [Fact]
    public async Task ACodeWorksOnce()
    {
        await using var host = await SignInHost.StartAsync();
        var (_, app) = await host.SignInFirstAsync();
        var code = app.GetCode();

        Assert.Equal(HttpStatusCode.OK, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, code)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, code)).Status);
    }

    [Theory]
    [InlineData("+{0}")]
    [InlineData("-{0}")]
    [InlineData("0{0}")]
    [InlineData("{0}\t")]
    [InlineData("{0}\n")]
    public async Task ACodeHasSixDigitsAndNothingElse(string format)
    {
        await using var host = await SignInHost.StartAsync();
        var (_, app) = await host.SignInFirstAsync();
        var code = app.GetCode();

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, string.Format(CultureInfo.InvariantCulture, format, code))).Status);
        Assert.Equal(HttpStatusCode.OK, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, code.Insert(3, " "))).Status);
    }

    [Fact]
    public async Task ACodeFromBeforeTheLastOneIsRefused()
    {
        await using var host = await SignInHost.StartAsync();
        var (_, app) = await host.SignInFirstAsync();

        Assert.Equal(HttpStatusCode.OK, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode(1))).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode())).Status);
        Assert.Equal(HttpStatusCode.OK, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode(2))).Status);
    }

    [Theory]
    [InlineData(-3, false)]
    [InlineData(-2, true)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public async Task ACodeWorksAMinuteBeforeAndAfterItsTime(int step, bool isAccepted)
    {
        await using var host = await SignInHost.StartAsync();
        var (_, app) = await host.SignInFirstAsync();
        host.Time.Now += TimeSpan.FromHours(1);

        Assert.Equal(isAccepted ? HttpStatusCode.OK : HttpStatusCode.Unauthorized, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode(step))).Status);
    }

    // The examples of RFC 6238, appendix B, with the last six of their eight digits
    [Theory]
    [InlineData(59, "287082")]
    [InlineData(1111111109, "081804")]
    [InlineData(1111111111, "050471")]
    [InlineData(1234567890, "005924")]
    [InlineData(2000000000, "279037")]
    [InlineData(20000000000, "353130")]
    public void TheCodesAreTheOnesOfTheStandard(long time, string code)
    {
        Assert.Equal(time / 30, AuthenticatorCode.FindStep("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", code, DateTimeOffset.FromUnixTimeSeconds(time), null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FiveWrongAttemptsLockTheAccountForFiveMinutes(bool isPasswordWrong)
    {
        await using var host = await SignInHost.StartAsync();
        var (_, app) = await host.SignInFirstAsync();

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SignInAsync("admin", isPasswordWrong ? OtherPassword : SignInHost.Password, isPasswordWrong ? app.GetCode() : app.GetWrongCode())).Status);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode())).Status);
        host.Time.Now += TimeSpan.FromMinutes(4.9);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode())).Status);
        host.Time.Now += TimeSpan.FromMinutes(0.2);
        Assert.Equal(HttpStatusCode.OK, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode())).Status);
    }

    /// <summary>One question more or less can be measured from outside.</summary>
    [Fact]
    public async Task EveryRefusalOfALockedAccountTakesTheSameQuestions()
    {
        await using var host = await SignInHost.StartAsync();
        await host.SignInFirstAsync();
        for (var i = 0; i < 5; i++)
        {
            await host.CreateVisitor().SignInAsync("admin", OtherPassword, null);
        }

        async Task<int> CountAsync(string name, string password)
        {
            var before = host.Statements.Count;
            Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SignInAsync(name, password, "123456")).Status);
            return host.Statements.Count - before;
        }

        var wrong = await CountAsync("admin", OtherPassword);

        Assert.True(wrong > 0);
        Assert.Equal(wrong, await CountAsync("admin", SignInHost.Password));
        Assert.Equal(wrong, await CountAsync("nobody-here", OtherPassword));
    }

    [Fact]
    public async Task PasswordsGetTheRecommendedRoundsAlsoWhenTheyAreOld()
    {
        await using var host = await SignInHost.StartAsync();
        // The one that the command "setup" made
        Assert.Equal(PasswordRules.HashRounds, await GetRoundsAsync(host));
        var (_, app) = await host.SignInFirstAsync();
        Assert.Equal(PasswordRules.HashRounds, await GetRoundsAsync(host));

        await host.UseAsync(async x =>
        {
            var database = x.GetRequiredService<VardhallDbContext>();
            var account = await database.Users.SingleAsync(Token);
            account.PasswordHash = new PasswordHasher<Account>(Options.Create(new PasswordHasherOptions { IterationCount = 100_000 })).HashPassword(account, SignInHost.Password);
            await database.SaveChangesAsync(Token);
        });
        Assert.Equal(100_000, await GetRoundsAsync(host));
        host.Time.Now += TimeSpan.FromMinutes(1);

        Assert.Equal(HttpStatusCode.OK, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode())).Status);
        Assert.Equal(PasswordRules.HashRounds, await GetRoundsAsync(host));
    }

    // Version 3 of the format of Identity has the number after one byte for the version and four for the algorithm
    private static async Task<int> GetRoundsAsync(SignInHost host)
    {
        var hash = "";
        await host.UseAsync(async x => hash = (await x.GetRequiredService<VardhallDbContext>().Users.AsNoTracking().SingleAsync(Token)).PasswordHash!);
        return BinaryPrimitives.ReadInt32BigEndian(Convert.FromBase64String(hash).AsSpan(5));
    }

    [Fact]
    public async Task WrongCodesLockTheAccountLongerEveryTime()
    {
        await using var host = await SignInHost.StartAsync();
        var (_, app) = await host.SignInFirstAsync();

        foreach (var minutes in new[] { 5, 10, 20, 40, 80, 160, 320, 320 })
        {
            await FailAsync(host, SignInHost.Password, app.GetWrongCode());
            host.Time.Now += TimeSpan.FromMinutes(minutes - 0.1);
            Assert.True(await host.Database.ReadAsync<DateTime>("SELECT \"LockoutEnd\" FROM accounts") > host.Time.Now.UtcDateTime);
            Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode())).Status);
            host.Time.Now += TimeSpan.FromMinutes(0.2);
        }

        // Getting in ends it
        Assert.Equal(HttpStatusCode.OK, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode())).Status);
        await FailAsync(host, SignInHost.Password, app.GetWrongCode());
        host.Time.Now += TimeSpan.FromMinutes(5.1);
        Assert.Equal(HttpStatusCode.OK, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode())).Status);
    }

    [Fact]
    public async Task WrongPasswordsNeverLockTheAccountLonger()
    {
        await using var host = await SignInHost.StartAsync();
        var (_, app) = await host.SignInFirstAsync();

        for (var i = 0; i < 3; i++)
        {
            await FailAsync(host, OtherPassword, null);
            host.Time.Now += TimeSpan.FromMinutes(5.1);
        }

        Assert.Equal(HttpStatusCode.OK, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode())).Status);
    }

    /// <summary>Somebody without the password would otherwise keep a long lock that somebody else started.</summary>
    [Fact]
    public async Task WrongPasswordsDoNotKeepALongLockGoing()
    {
        await using var host = await SignInHost.StartAsync();
        var (_, app) = await host.SignInFirstAsync();
        foreach (var minutes in new[] { 5, 10, 20 })
        {
            await FailAsync(host, SignInHost.Password, app.GetWrongCode());
            host.Time.Now += TimeSpan.FromMinutes(minutes + 0.1);
        }

        await FailAsync(host, OtherPassword, null);
        host.Time.Now += TimeSpan.FromMinutes(5.1);

        // One wrong code among them is enough, or four codes and a wrong password would avoid the longer lock
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetWrongCode())).Status);
        for (var i = 0; i < 4; i++)
        {
            await host.CreateVisitor().SignInAsync("admin", OtherPassword, null);
        }

        host.Time.Now += TimeSpan.FromMinutes(39);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode())).Status);
        host.Time.Now += TimeSpan.FromMinutes(1.1);
        Assert.Equal(HttpStatusCode.OK, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode())).Status);
    }

    [Fact]
    public async Task ManyWrongAttemptsAtOnceAreAllCounted()
    {
        await using var host = await SignInHost.StartAsync();
        var (_, app) = await host.SignInFirstAsync();

        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => host.CreateVisitor().SignInAsync("admin", OtherPassword, null)));

        // One that the host could not check is not counted, and says nothing about the password
        Assert.All(answers, x => Assert.True(x.Status == HttpStatusCode.Unauthorized, $"{x.Status} {x.Body} {string.Join('\n', host.Lines.Where(l => l.Contains("Exception", StringComparison.Ordinal)))}"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode())).Status);
        Assert.Equal(5L, await host.Database.ReadAsync<long>("SELECT count(*) FROM audit_entries WHERE \"Action\" = 'Sign-in refused, wrong password'"));
    }

    /// <summary>Whoever sent it does not learn whether the password was right, so nothing is lost when it is not counted.</summary>
    [Theory]
    [InlineData(OtherPassword)]
    [InlineData(SignInHost.Password)]
    public async Task AnAttemptThatTheDatabaseLosesSaysNothingAboutThePassword(string password)
    {
        await using var host = await SignInHost.StartAsync();
        var (_, app) = await host.SignInFirstAsync();
        Task<(HttpStatusCode Status, string Body)> lost;
        await using (await host.Database.LockAsync("audit_entries"))
        {
            // The password was checked, and only the entry is missing
            lost = host.CreateVisitor().SignInAsync("admin", password, app.GetCode());
            await host.Database.WaitForLocksAsync(1);
            await host.Database.ReadAsync<bool>("SELECT bool_and(pg_terminate_backend(pid)) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'");
        }

        var (status, body) = await lost;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Contains("The database of Vardhall does not work at the moment", body, StringComparison.Ordinal);

        for (var i = 0; i < 4; i++)
        {
            await host.CreateVisitor().SignInAsync("admin", OtherPassword, null);
        }

        // Only four were counted
        Assert.Equal(HttpStatusCode.OK, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode())).Status);
    }

    [Fact]
    public async Task EveryRefusalLooksTheSame()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, app) = await host.SignInFirstAsync();
        var (_, adaApp, ada) = await host.AddAsync(administrator, "ada", Role.Viewer);
        var (_, _, bob) = await host.AddAsync(administrator, "bob", Role.Viewer);
        await administrator.SendAsync("PATCH", $"api/accounts/{bob}", new AccountChange(null, true));
        await administrator.SendAsync("POST", "api/accounts", new AccountRequest("never-opened", Role.Viewer));

        var wrongPassword = await host.CreateVisitor().SignInAsync("admin", OtherPassword, app.GetCode());
        for (var i = 0; i < 5; i++)
        {
            await host.CreateVisitor().SignInAsync("ada", OtherPassword, null);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.Status);
        Assert.Equal(wrongPassword, await host.CreateVisitor().SignInAsync("nobody", OtherPassword, null));
        Assert.Equal(wrongPassword, await host.CreateVisitor().SignInAsync("ada", SignInHost.Password, adaApp.GetCode()));
        Assert.Equal(wrongPassword, await host.CreateVisitor().SignInAsync("bob", SignInHost.Password, null));
        Assert.Equal(wrongPassword, await host.CreateVisitor().SignInAsync("never-opened", SignInHost.Password, null));
        Assert.Equal(wrongPassword, await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetWrongCode()));
        Assert.Equal(wrongPassword, await host.CreateVisitor().SignInAsync("admin", null, null));
        Assert.Equal(wrongPassword, await host.CreateVisitor().SignInAsync("ad\0min", OtherPassword, null));
        Assert.Equal(wrongPassword, await host.CreateVisitor().SignInAsync("ad\uFFFFmin", OtherPassword, null));
        Assert.Equal(wrongPassword, await host.CreateVisitor().SignInAsync("admin", "zero \0 character", null));
        Assert.Equal(wrongPassword, await host.CreateVisitor().SignInAsync("admin", new string('x', 10_000), null));
        Assert.NotEqual(Guid.Empty, ada);
    }

    [Theory]
    [InlineData("198.51.100.7", "198.51.100.7", "198.51.100.8")]
    [InlineData("2001:db8:0:7::1", "2001:db8:0:7:1234::2", "2001:db8:0:8::1")]
    public async Task ManyAttemptsStopOnlyTheirOwnClient(string address, string sameClient, string otherClient)
    {
        await using var host = await SignInHost.StartAsync();
        var (visitor, app) = await host.SignInFirstAsync();

        // They are refused before the database is asked, so all of them are in one minute
        var answers = await Task.WhenAll(Enumerable.Range(0, SignInLimits.AttemptsPerMinute + 10).Select(_ => CreateVisitor(address).SendAsync("POST", "api/link", new LinkUse("x"))));

        Assert.Equal(SignInLimits.AttemptsPerMinute, answers.Count(x => x.Status == HttpStatusCode.Unauthorized));
        Assert.Equal(10, answers.Count(x => x.Status == HttpStatusCode.TooManyRequests));
        var (status, body) = await CreateVisitor(sameClient).SignInAsync("admin", SignInHost.Password, app.GetCode());
        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Contains("Wait a minute", body, StringComparison.Ordinal);

        // Whoever is signed in does not notice, also at the same address
        visitor.Address = address;
        Assert.Equal(HttpStatusCode.OK, await visitor.ReadAsync());
        Assert.Equal(HttpStatusCode.OK, (await visitor.SendAsync("GET", "api/session")).Status);
        Assert.Equal(HttpStatusCode.OK, (await CreateVisitor(otherClient).SignInAsync("admin", SignInHost.Password, app.GetCode())).Status);

        Visitor CreateVisitor(string from) => new(host.Client) { Address = from };
    }

    /// <summary>One customer can have thousands of them.</summary>
    [Fact]
    public async Task ManyNetworksOfOneCustomerCountTogether()
    {
        await using var host = await SignInHost.StartAsync();

        var answers = await Task.WhenAll(Enumerable.Range(0, SignInLimits.AttemptsPerMinuteOfSite + 10).Select(i => SendAsync($"2001:db8:0:{i:x}::1")));

        Assert.Equal(SignInLimits.AttemptsPerMinuteOfSite, answers.Count(x => x == HttpStatusCode.Unauthorized));
        Assert.Equal(10, answers.Count(x => x == HttpStatusCode.TooManyRequests));
        Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync("2001:db8:1::1"));
        Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync("198.51.100.7"));

        async Task<HttpStatusCode> SendAsync(string from) => (await new Visitor(host.Client) { Address = from }.SendAsync("POST", "api/link", new LinkUse("x"))).Status;
    }

    [Fact]
    public async Task AnInventedAddressGivesNoMoreAttempts()
    {
        await using var host = await SignInHost.StartAsync("--proxy-network", "192.0.2.0/24");

        var answers = await Task.WhenAll(Enumerable.Range(0, SignInLimits.AttemptsPerMinute + 10).Select(_ => host.CreateVisitor().SendAsync("POST", "api/link", new LinkUse("x"))));

        Assert.Equal(10, answers.Count(x => x.Status == HttpStatusCode.TooManyRequests));
    }

    [Fact]
    public async Task ManySignInsAtOnceLeaveTheDatabaseToTheOthers()
    {
        await using var host = await SignInHost.StartAsync();
        var (visitor, app) = await host.SignInFirstAsync();
        Task<(HttpStatusCode Status, string Body)>[] attempts;

        await using (await host.Database.LockAsync("audit_entries"))
        {
            attempts = [.. Enumerable.Range(0, 40).Select(x => host.CreateVisitor().SignInAsync($"nobody-{x}", OtherPassword, null))];
            await host.Database.WaitForLocksAsync(SignInLimits.AttemptsAtOnce);
            await Task.Delay(TimeSpan.FromSeconds(2), Token);

            Assert.Equal((long)SignInLimits.AttemptsAtOnce, await host.Database.ReadAsync<long>("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'"));
            Assert.Equal(HttpStatusCode.OK, await visitor.ReadAsync());
            Assert.Equal(HttpStatusCode.OK, (await visitor.SendAsync("GET", "health")).Status);
        }

        Assert.All(await Task.WhenAll(attempts), x => Assert.Equal(HttpStatusCode.Unauthorized, x.Status));
        Assert.Equal(HttpStatusCode.OK, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode())).Status);
    }

    [Theory]
    [InlineData("api/sign-in/local")]
    [InlineData("api/sign-in/invented")]
    [InlineData("api/link")]
    [InlineData("api/set-up")]
    public async Task ALargeRequestIsNotReadToGetIn(string address)
    {
        await using var host = await SignInHost.StartAsync("--sign-in", "local,invented");
        var visitor = host.CreateVisitor();
        await visitor.SignInAsync("admin", host.FirstPassword, null);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await visitor.SendAsync("POST", address, new LinkUse(new string('x', SignInLimits.MaximumRequest)))).Status);
    }

    [Fact]
    public async Task AnUnfinishedRequestKeepsNobodyWaiting()
    {
        await using var host = await SignInHost.StartAsync();
        var (_, app) = await host.SignInFirstAsync();
        var slow = new List<TcpClient>();
        try
        {
            for (var i = 0; i < SignInLimits.AttemptsAtOnce * 2; i++)
            {
                var client = new TcpClient();
                slow.Add(client);
                await client.ConnectAsync(host.Client.BaseAddress!.Host, host.Client.BaseAddress.Port, Token);
                await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
                    $"POST /api/sign-in/local HTTP/1.1\r\nHost: localhost\r\nX-Vardhall-Request: 1\r\nContent-Type: application/json\r\nContent-Length: 100\r\n\r\n{{"), Token);
            }

            var signIn = host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode());

            // Sooner than the server gives up on a slow request
            Assert.Equal(HttpStatusCode.OK, (await signIn.WaitAsync(TimeSpan.FromSeconds(4), Token)).Status);
        }
        finally
        {
            slow.ForEach(x => x.Dispose());
        }
    }

    // Otherwise many attempts at once would be faster for a name without an account
    [Theory]
    [InlineData("admin")]
    [InlineData("nobody")]
    public async Task AttemptsForOneNameTakeTurnsAlsoWithoutAnAccount(string name)
    {
        await using var host = await SignInHost.StartAsync();
        await host.SignInFirstAsync();
        Task<(HttpStatusCode Status, string Body)>[] attempts;

        await using (await host.Database.LockAsync("audit_entries"))
        {
            attempts = [.. Enumerable.Range(0, 3).Select(_ => host.CreateVisitor().SignInAsync(name, OtherPassword, null))];
            await host.Database.WaitForLocksAsync(3);

            // Only the one that got as far as its entry has checked the password
            Assert.Equal(1L, await host.Database.ReadAsync<long>("SELECT count(*) FROM pg_locks WHERE NOT granted AND relation = (SELECT oid FROM pg_class WHERE relname = 'audit_entries')"));
        }

        Assert.All(await Task.WhenAll(attempts), x => Assert.Equal(HttpStatusCode.Unauthorized, x.Status));
    }

    [Fact]
    public async Task ASessionEndsAfterEightHoursEvenWhenItIsUsed()
    {
        await using var host = await SignInHost.StartAsync();
        var (visitor, _) = await host.SignInFirstAsync();

        for (var hour = 0; hour < 7; hour++)
        {
            host.Time.Now += TimeSpan.FromHours(1);
            Assert.Equal(HttpStatusCode.OK, (await visitor.SendAsync("GET", "api/session")).Status);
        }

        host.Time.Now += TimeSpan.FromMinutes(59);
        Assert.Equal(HttpStatusCode.OK, (await visitor.SendAsync("GET", "api/session")).Status);
        host.Time.Now += TimeSpan.FromMinutes(1);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.SendAsync("GET", "api/session")).Status);
    }

    [Fact]
    public async Task AfterSigningOutTheCookieIsWorthNothing()
    {
        await using var host = await SignInHost.StartAsync();
        var (visitor, _) = await host.SignInFirstAsync();
        var cookie = visitor.Cookie;

        Assert.Equal(HttpStatusCode.NoContent, (await visitor.SendAsync("DELETE", "api/session")).Status);

        Assert.Null(visitor.Cookie);
        visitor.Cookie = cookie;
        Assert.Equal(HttpStatusCode.Unauthorized, await visitor.ReadAsync());
    }

    [Fact]
    public async Task AChangeFromAnotherWebSiteIsRefused()
    {
        await using var host = await SignInHost.StartAsync();
        var (visitor, _) = await host.SignInFirstAsync();
        visitor.SendsHeader = false;

        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.SendAsync("POST", "api/accounts", new AccountRequest("ada", Role.Administrator))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.SendAsync("DELETE", "api/session")).Status);

        visitor.SendsHeader = true;
        Assert.Single(await visitor.GetAsync<IReadOnlyList<AccountInfo>>("GET", "api/accounts"));
    }

    [Fact]
    public async Task AnotherProviderNeedsNoOtherAccount()
    {
        await using var host = await SignInHost.StartAsync("--sign-in", "local,invented");
        var (administrator, _) = await host.SignInFirstAsync();
        var (local, app, id) = await host.AddAsync(administrator, "ada", Role.Editor);
        await host.LinkAsync(id, "subject-1");
        var visitor = host.CreateVisitor();

        Assert.Equal(["local", "invented"], (await visitor.GetAsync<IReadOnlyList<SignInChoice>>("GET", "api/sign-in")).Select(x => x.Name));
        Assert.Equal(HttpStatusCode.OK, (await visitor.SendAsync("POST", "api/sign-in/invented", new InventedProvider.InventedPerson("subject-1", "Ada", "new@example.com"))).Status);

        var expected = await local.GetAsync<SessionInfo>("GET", "api/session");
        Assert.Equivalent(expected, await visitor.GetAsync<SessionInfo>("GET", "api/session"), strict: true);
        Assert.Equal(HttpStatusCode.OK, (await host.CreateVisitor().SignInAsync("ada", SignInHost.Password, app.GetCode())).Status);
        Assert.Equal(["invented", "local"], (await administrator.GetAsync<IReadOnlyList<AccountInfo>>("GET", "api/accounts")).Single(x => x.Id == id).Providers);
    }

    [Fact]
    public async Task SomebodyTheProviderKnowsButVardhallDoesNotIsRefused()
    {
        await using var host = await SignInHost.StartAsync("--sign-in", "local,invented");
        var (administrator, _) = await host.SignInFirstAsync();
        var (_, _, id) = await host.AddAsync(administrator, "ada", Role.Administrator);
        await host.LinkAsync(id, "subject-1");
        var visitor = host.CreateVisitor();

        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.SendAsync("POST", "api/sign-in/invented", new InventedProvider.InventedPerson("subject-2", "ada", "ada@example.com"))).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.SendAsync("POST", "api/sign-in/invented", new InventedProvider.InventedPerson(id.ToString(), "ada", "ada@example.com"))).Status);

        Assert.Null(visitor.Cookie);
        Assert.Equal(2, (await administrator.GetAsync<IReadOnlyList<AccountInfo>>("GET", "api/accounts")).Count);
    }

    [Fact]
    public async Task AProviderThatIsOffLetsNobodyIn()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        await host.LinkAsync(await SignInHost.GetIdAsync(administrator, "admin"), "subject-1");

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SendAsync("POST", "api/sign-in/invented", new InventedProvider.InventedPerson("subject-1", "", ""))).Status);
    }

    [Fact]
    public async Task ABlockedAccountIsOutAtTheNextRequest()
    {
        await using var host = await SignInHost.StartAsync("--sign-in", "local,invented");
        var (administrator, _) = await host.SignInFirstAsync();
        var (visitor, app, id) = await host.AddAsync(administrator, "ada", Role.Viewer);
        await host.LinkAsync(id, "subject-1");
        Assert.Equal(HttpStatusCode.OK, await visitor.ReadAsync());

        Assert.Equal(HttpStatusCode.NoContent, (await administrator.SendAsync("PATCH", $"api/accounts/{id}", new AccountChange(null, true))).Status);

        Assert.Equal(HttpStatusCode.Unauthorized, await visitor.ReadAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SignInAsync("ada", SignInHost.Password, app.GetCode())).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SendAsync("POST", "api/sign-in/invented", new InventedProvider.InventedPerson("subject-1", "", ""))).Status);

        await administrator.SendAsync("PATCH", $"api/accounts/{id}", new AccountChange(null, false));
        Assert.Equal(HttpStatusCode.Unauthorized, await visitor.ReadAsync());
        Assert.Equal(HttpStatusCode.OK, (await host.CreateVisitor().SignInAsync("ada", SignInHost.Password, app.GetCode())).Status);
    }

    [Theory]
    [InlineData("short but new")]
    [InlineData("fourteen chars")]
    [InlineData("aaaaaaaaaaaaaaaaaaaa")]
    [InlineData("PasswordPassword1!")]
    [InlineData("adminADMIN-1234567")]
    [InlineData("qwertzuiopVardhall")]
    public async Task APasswordThatIsEasyToGuessIsRefused(string password)
    {
        await using var host = await SignInHost.StartAsync();
        var visitor = host.CreateVisitor();
        await visitor.SignInAsync("admin", host.FirstPassword, null);
        var info = await visitor.GetAsync<SetUpInfo>("GET", "api/set-up");

        var (status, _) = await visitor.SendAsync("POST", "api/set-up", new SetUpRequest(password, new AuthenticatorApp(info.Key, host.Time).GetCode()));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(HttpStatusCode.Forbidden, await visitor.ReadAsync());
    }

    [Fact]
    public async Task WithoutTheDatabaseNobodyGetsIn()
    {
        await using var host = await SignInHost.StartAsync();
        var (visitor, app) = await host.SignInFirstAsync();
        await host.UseAsync(x => x.GetRequiredService<VardhallDbContext>().Database.ExecuteSqlRawAsync("ALTER TABLE sessions RENAME TO sessions_gone; ALTER TABLE accounts RENAME TO accounts_gone", Token));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, await visitor.ReadAsync());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode())).Status);
        Assert.Empty(host.Hub.Paths);
    }

    [Fact]
    public async Task WithoutTheDatabaseTheHostIsAliveButNotHealthy()
    {
        await using var host = await SignInHost.StartAsync();
        var (visitor, _) = await host.SignInFirstAsync();
        await host.Database.DisposeAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await host.CreateVisitor().SendAsync("GET", "health")).Status);
        Assert.Equal(HttpStatusCode.OK, (await visitor.SendAsync("GET", "alive")).Status);
    }

    [Fact]
    public async Task NothingSecretIsStoredOrLogged()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, app) = await host.SignInFirstAsync();
        var link = await administrator.GetAsync<PersonalLinkInfo>("POST", "api/accounts", new AccountRequest("ada", Role.Viewer));
        var key = await administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest("pipeline", KeyPurpose.Read, new DateOnly(2026, 6, 1)));
        const string TypedInTheWrongField = "my own secret in the name field";
        await host.CreateVisitor().SignInAsync(TypedInTheWrongField, OtherPassword, app.GetWrongCode());
        await host.CreateVisitor().SendAsync("POST", "api/link", new LinkUse(link.Address.Split('#')[1] + "x"));
        await new Visitor(host.Client) { Key = key.Key }.ReadAsync();

        var stored = await host.Database.ReadAsync<string>("""
            SELECT string_agg(t, ' ') FROM (
              SELECT accounts::text t FROM accounts UNION ALL SELECT sessions::text FROM sessions UNION ALL SELECT personal_links::text FROM personal_links
              UNION ALL SELECT keys::text FROM keys UNION ALL SELECT audit_entries::text FROM audit_entries) x
            """);
        var logged = string.Join('\n', host.Lines);
        foreach (var secret in new[] { host.FirstPassword, SignInHost.Password, OtherPassword, TypedInTheWrongField, administrator.Cookie!, link.Address.Split('#')[1], key.Key, key.Key[KeyService.Prefix.Length..] })
        {
            Assert.DoesNotContain(secret, stored, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, logged, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task AnAccountFromBeforeTheStepsWereKeptStillWorks()
    {
        await using var host = await SignInHost.StartAsync();
        var (_, app) = await host.SignInFirstAsync();
        var used = app.GetCode();
        await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, used);

        await host.UseAsync(async x =>
        {
            var migrator = x.GetRequiredService<VardhallDbContext>().GetService<IMigrator>();
            await migrator.MigrateAsync("20261226145148_Accounts", Token);
            await migrator.MigrateAsync(cancellationToken: Token);
        });

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, used)).Status);
        host.Time.Now += TimeSpan.FromMinutes(1);
        Assert.Equal(HttpStatusCode.OK, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode(1))).Status);
    }

    [Fact]
    public async Task TheMigrationsMatchTheModel()
    {
        await using var host = await SignInHost.StartAsync();

        await host.UseAsync(x =>
        {
            Assert.False(x.GetRequiredService<VardhallDbContext>().Database.HasPendingModelChanges());
            return Task.CompletedTask;
        });
    }

    private static async Task FailAsync(SignInHost host, string password, string? code)
    {
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SignInAsync("admin", password, code)).Status);
        }
    }
}
