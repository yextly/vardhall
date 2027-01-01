using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

public sealed class AccountTests
{
    private const string NewPassword = "copper lantern beside orchard";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheSetUpLeavesOneAdministratorHoweverOftenItRuns()
    {
        await using var host = await SignInHost.StartAsync();
        var (_, app) = await host.SignInFirstAsync();
        File.Delete(host.PasswordFile);

        var output = await host.RunSetUpAsync();

        Assert.Contains("No password was created", output, StringComparison.Ordinal);
        Assert.False(File.Exists(host.PasswordFile));
        Assert.Equal(1L, await host.Database.ReadAsync<long>("SELECT count(*) FROM accounts"));
        Assert.Equal(HttpStatusCode.OK, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode())).Status);
    }

    [Fact]
    public async Task TwoSetUpsAtOnceLeaveOneAdministratorAndOnePassword()
    {
        await using var database = await TestDatabase.CreateAsync();
        var files = Enumerable.Range(0, 4).Select(_ => Path.Combine(Path.GetTempPath(), $"vardhall-{Guid.NewGuid():N}")).ToList();
        try
        {
            await Task.WhenAll(files.Select(x => RunAsync(database, "setup", "--password-file", x)));

            Assert.Single(files, File.Exists);
            Assert.Equal(1L, await database.ReadAsync<long>("SELECT count(*) FROM accounts"));
        }
        finally
        {
            files.ForEach(File.Delete);
        }
    }

    [Fact]
    public async Task ASetUpThatStoppedHalfwayIsDoneAgain()
    {
        await using var database = await TestDatabase.CreateAsync();
        var folder = Directory.CreateTempSubdirectory("vardhall-").FullName;
        try
        {
            // The password cannot be written, which is the last step before the account is saved
            await Assert.ThrowsAnyAsync<IOException>(() => RunAsync(database, "setup", "--password-file", Path.Combine(folder, "missing", "password")));
            Assert.Equal(0L, await database.ReadAsync<long>("SELECT count(*) FROM accounts"));

            var file = Path.Combine(folder, "password");
            await File.WriteAllTextAsync(file, "left by an earlier run", Token);
            await RunAsync(database, "setup", "--password-file", file);

            Assert.Equal(1L, await database.ReadAsync<long>("SELECT count(*) FROM accounts"));
            Assert.DoesNotContain("earlier", await File.ReadAllTextAsync(file, Token), StringComparison.Ordinal);
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task WithoutASetUpTheHostDoesNotStart()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var app = WebHost.Create(["--urls", "http://127.0.0.1:0", "--plugins", "http://127.0.0.1:1", "--VARDHALL_DATABASE", database.ConnectionString]);

        var failure = await Assert.ThrowsAsync<WebHostException>(() => app.StartAsync(Token));

        Assert.Contains("setup", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADatabaseOfANewerVersionIsRefusedAndNotChanged()
    {
        await using var database = await TestDatabase.CreateAsync();
        var file = Path.Combine(Path.GetTempPath(), $"vardhall-{Guid.NewGuid():N}");
        try
        {
            await RunAsync(database, "setup", "--password-file", file);
            File.Delete(file);
            // One step that this version does not know, and one that it still has to do
            const string Missing = "20261226145148_Accounts";
            await database.ReadAsync<string>($"""UPDATE "__EFMigrationsHistory" SET "MigrationId" = '99990101000000_Later' WHERE "MigrationId" = '{Missing}' RETURNING "MigrationId" """);

            var failure = await Assert.ThrowsAsync<WebHostException>(() => RunAsync(database, "setup", "--password-file", file));
            Assert.Contains("newer version", failure.Message, StringComparison.Ordinal);
            Assert.Equal(0L, await database.ReadAsync<long>($"""SELECT count(*) FROM "__EFMigrationsHistory" WHERE "MigrationId" = '{Missing}'"""));
            Assert.False(File.Exists(file));

            failure = await Assert.ThrowsAsync<WebHostException>(() => RunAsync(database, AccountCommands.Recover));
            Assert.Contains("newer version", failure.Message, StringComparison.Ordinal);

            await using var app = WebHost.Create(["--urls", "http://127.0.0.1:0", "--plugins", "http://127.0.0.1:1", "--VARDHALL_DATABASE", database.ConnectionString]);
            failure = await Assert.ThrowsAsync<WebHostException>(() => app.StartAsync(Token));
            Assert.Contains("newer version", failure.Message, StringComparison.Ordinal);
            // It would not help, and the message must not send anybody there
            Assert.DoesNotContain("setup", failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task ASetUpThatWaitedForANewerOneIsRefused()
    {
        await using var database = await TestDatabase.CreateAsync();
        var file = Path.Combine(Path.GetTempPath(), $"vardhall-{Guid.NewGuid():N}");
        try
        {
            await RunAsync(database, "setup", "--password-file", file);

            await using var newer = new NpgsqlConnection(database.ConnectionString);
            await newer.OpenAsync(Token);
            await using var take = new NpgsqlCommand($"SELECT pg_advisory_lock({VardhallDbContext.TablesLock})", newer);
            await take.ExecuteNonQueryAsync(Token);
            var waiting = RunAsync(database, "setup", "--password-file", file);
            await database.WaitForLocksAsync(1);
            await using var change = new NpgsqlCommand("""INSERT INTO "__EFMigrationsHistory" VALUES ('99990101000000_Later', '99.0.0')""", newer);
            await change.ExecuteNonQueryAsync(Token);
            // On its own. Together, the lock would end before the others can see the new row
            await using var release = new NpgsqlCommand($"SELECT pg_advisory_unlock({VardhallDbContext.TablesLock})", newer);
            await release.ExecuteNonQueryAsync(Token);

            var failure = await Assert.ThrowsAsync<WebHostException>(() => waiting);
            Assert.Contains("newer version", failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task APersonalLinkWorksOnce()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        var token = (await administrator.GetAsync<PersonalLinkInfo>("POST", "api/accounts", new AccountRequest("ada", Role.Viewer))).Address.Split('#')[1];
        var (first, second) = (host.CreateVisitor(), host.CreateVisitor());
        await first.GetAsync<SignInAnswer>("POST", "api/link", new LinkUse(token));
        await second.GetAsync<SignInAnswer>("POST", "api/link", new LinkUse(token));

        await first.SetUpAsync(SignInHost.Password);

        Assert.Equal(HttpStatusCode.Unauthorized, (await second.SendAsync("GET", "api/set-up")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SendAsync("POST", "api/link", new LinkUse(token))).Status);
        Assert.Equal(HttpStatusCode.OK, await first.ReadAsync());
    }

    [Fact]
    public async Task APersonalLinkEndsAfterADay()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        var token = (await administrator.GetAsync<PersonalLinkInfo>("POST", "api/accounts", new AccountRequest("ada", Role.Viewer))).Address.Split('#')[1];

        host.Time.Now += TimeSpan.FromHours(24);

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SendAsync("POST", "api/link", new LinkUse(token))).Status);
    }

    [Fact]
    public async Task ANewLinkReplacesPasswordAppAndSessions()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        var (lost, oldApp, id) = await host.AddAsync(administrator, "ada", Role.Viewer);
        Assert.Equal(HttpStatusCode.OK, await lost.ReadAsync());

        var link = await administrator.GetAsync<PersonalLinkInfo>("POST", $"api/accounts/{id}/link");
        // Before anybody opens the link
        Assert.Equal(HttpStatusCode.Unauthorized, await lost.ReadAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SignInAsync("ada", SignInHost.Password, oldApp.GetCode())).Status);
        Assert.Equal(HttpStatusCode.OK, await administrator.ReadAsync());

        var visitor = host.CreateVisitor();
        await visitor.GetAsync<SignInAnswer>("POST", "api/link", new LinkUse(link.Address.Split('#')[1]));
        var newApp = await visitor.SetUpAsync(NewPassword);

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SignInAsync("ada", SignInHost.Password, newApp.GetCode())).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SignInAsync("ada", NewPassword, oldApp.GetCode())).Status);
        Assert.Equal(HttpStatusCode.OK, (await host.CreateVisitor().SignInAsync("ada", NewPassword, newApp.GetCode())).Status);
    }

    /// <summary>Otherwise the page could not show the link.</summary>
    [Fact]
    public async Task ALinkForTheOwnAccountKeepsTheSessionUntilItIsUsed()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, app) = await host.SignInFirstAsync();
        var (_, _, other) = await host.AddAsync(administrator, "ada", Role.Administrator);
        var link = await administrator.GetAsync<PersonalLinkInfo>("POST", $"api/accounts/{await SignInHost.GetIdAsync(administrator, "admin")}/link");

        Assert.Equal(HttpStatusCode.OK, await administrator.ReadAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode())).Status);
        // The other one is the only administrator who can sign in now
        Assert.Equal(HttpStatusCode.Conflict, (await administrator.SendAsync("PATCH", $"api/accounts/{other}", new AccountChange(null, true))).Status);

        var visitor = host.CreateVisitor();
        await visitor.GetAsync<SignInAnswer>("POST", "api/link", new LinkUse(link.Address.Split('#')[1]));
        await visitor.SetUpAsync(NewPassword);

        Assert.Equal(HttpStatusCode.Unauthorized, await administrator.ReadAsync());
        Assert.Equal(HttpStatusCode.OK, await visitor.ReadAsync());
    }

    [Fact]
    public async Task ASignInWhileALinkIsMadeLeavesNoSession()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        var (_, app, id) = await host.AddAsync(administrator, "ada", Role.Viewer);
        var visitor = host.CreateVisitor();
        Task<(HttpStatusCode Status, string Body)> signIn;
        Task<PersonalLinkInfo> link;

        await using (await host.Database.LockAsync("audit_entries"))
        {
            signIn = visitor.SignInAsync("ada", SignInHost.Password, app.GetCode());
            await host.Database.WaitForLocksAsync(1);
            link = administrator.GetAsync<PersonalLinkInfo>("POST", $"api/accounts/{id}/link");
            await host.Database.WaitForLocksAsync(2);
        }

        Assert.Equal(HttpStatusCode.OK, (await signIn).Status);
        await link;
        Assert.Equal(HttpStatusCode.Unauthorized, await visitor.ReadAsync());
        Assert.False((await administrator.GetAsync<IReadOnlyList<AccountInfo>>("GET", "api/accounts")).Single(x => x.Id == id).IsSetUp);
    }

    [Fact]
    public async Task TheContainerLetsALockedAdministratorBackIn()
    {
        await using var host = await SignInHost.StartAsync();
        var (_, app) = await host.SignInFirstAsync();
        await LockAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode())).Status);

        var token = (await host.RunAsync(AccountCommands.Recover)).Split('#')[1].Trim();
        // Somebody goes on typing wrong passwords
        await LockAsync();
        var visitor = host.CreateVisitor();
        await visitor.GetAsync<SignInAnswer>("POST", "api/link", new LinkUse(token));
        await visitor.SetUpAsync(NewPassword);
        await LockAsync();

        Assert.Equal(HttpStatusCode.OK, await visitor.ReadAsync());

        async Task LockAsync()
        {
            for (var i = 0; i < 5; i++)
            {
                await host.CreateVisitor().SignInAsync("admin", "somebody guesses this one", null);
            }

            Assert.True(await host.Database.ReadAsync<bool>("SELECT \"LockoutEnd\" IS NOT NULL FROM accounts"));
        }
    }

    [Fact]
    public async Task OnlyWhatCouldBeALinkIsRecorded()
    {
        await using var host = await SignInHost.StartAsync();
        var refused = "SELECT count(*) FROM audit_entries WHERE \"Action\" = 'Personal link refused'";

        foreach (var token in new[] { null, "", "x", new string('x', 42), new string('é', 43) })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SendAsync("POST", "api/link", new LinkUse(token))).Status);
        }

        Assert.Equal(0L, await host.Database.ReadAsync<long>(refused));
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SendAsync("POST", "api/link", new LinkUse(SecretToken.Create()))).Status);
        Assert.Equal(1L, await host.Database.ReadAsync<long>(refused));
    }

    [Fact]
    public async Task OnlyTheNewestPersonalLinkWorks()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        var (_, _, id) = await host.AddAsync(administrator, "ada", Role.Viewer);
        var first = (await administrator.GetAsync<PersonalLinkInfo>("POST", $"api/accounts/{id}/link")).Address.Split('#')[1];
        var opened = host.CreateVisitor();
        await opened.GetAsync<SignInAnswer>("POST", "api/link", new LinkUse(first));

        var second = (await administrator.GetAsync<PersonalLinkInfo>("POST", $"api/accounts/{id}/link")).Address.Split('#')[1];

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SendAsync("POST", "api/link", new LinkUse(first))).Status);
        // Also for somebody who opened it before
        Assert.Equal(HttpStatusCode.Unauthorized, (await opened.SendAsync("GET", "api/set-up")).Status);
        Assert.Equal(HttpStatusCode.OK, (await host.CreateVisitor().SendAsync("POST", "api/link", new LinkUse(second))).Status);
    }

    [Fact]
    public async Task TheContainerCanLetAnAdministratorBackIn()
    {
        await using var host = await SignInHost.StartAsync();
        await host.SignInFirstAsync();

        var output = await host.RunAsync(AccountCommands.Recover, "--account", "admin");
        var token = output.Split('#')[1].Trim();
        host.Time.Now += TimeSpan.FromMinutes(14);
        var visitor = host.CreateVisitor();
        await visitor.GetAsync<SignInAnswer>("POST", "api/link", new LinkUse(token));
        await visitor.SetUpAsync(NewPassword);

        Assert.Contains((await visitor.GetAsync<AuditPage>("GET", "api/audit")).Lines, x => x.Action.Contains("recovery link", StringComparison.Ordinal));

        var late = (await host.RunAsync(AccountCommands.Recover)).Split('#')[1].Trim();
        host.Time.Now += TimeSpan.FromMinutes(15);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SendAsync("POST", "api/link", new LinkUse(late))).Status);
        await Assert.ThrowsAsync<WebHostException>(() => host.RunAsync(AccountCommands.Recover, "--account", "nobody"));
    }

    /// <summary>Nobody can sign in with it until its link is used.</summary>
    [Fact]
    public async Task ARecoveredAdministratorIsNotTheOneThatIsLeft()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        await host.AddAsync(administrator, "ada", Role.Administrator);
        await host.RunAsync(AccountCommands.Recover, "--account", "ada");
        var id = await SignInHost.GetIdAsync(administrator, "admin");

        Assert.Equal(HttpStatusCode.Conflict, (await administrator.SendAsync("PATCH", $"api/accounts/{id}", new AccountChange(null, true))).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await administrator.SendAsync("PATCH", $"api/accounts/{id}", new AccountChange(Role.Viewer, null))).Status);
        Assert.Equal(HttpStatusCode.OK, await administrator.ReadAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARecoveredAccountOpensOnlyWithTheLink(bool isBlocked)
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        var (session, app, id) = await host.AddAsync(administrator, "ada", Role.Administrator);
        if (isBlocked)
        {
            await administrator.SendAsync("PATCH", $"api/accounts/{id}", new AccountChange(null, true));
        }

        var token = (await host.RunAsync(AccountCommands.Recover, "--account", "ada")).Split('#')[1].Trim();

        Assert.Equal(HttpStatusCode.Unauthorized, await session.ReadAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateVisitor().SignInAsync("ada", SignInHost.Password, app.GetCode())).Status);
        Assert.Equal(HttpStatusCode.OK, await administrator.ReadAsync());

        var visitor = host.CreateVisitor();
        await visitor.GetAsync<SignInAnswer>("POST", "api/link", new LinkUse(token));
        await visitor.SetUpAsync(NewPassword);
        Assert.Equal(HttpStatusCode.OK, await visitor.ReadAsync());
    }

    [Fact]
    public async Task ASignInDuringTheRecoveryLeavesNoSession()
    {
        await using var host = await SignInHost.StartAsync();
        var (_, app) = await host.SignInFirstAsync();
        var visitor = host.CreateVisitor();
        Task<(HttpStatusCode Status, string Body)> signIn;
        Task<string> recovery;

        await using (await host.Database.LockAsync("audit_entries"))
        {
            // The password was right, and only the entry is missing
            signIn = visitor.SignInAsync("admin", SignInHost.Password, app.GetCode());
            await host.Database.WaitForLocksAsync(1);
            recovery = host.RunAsync(AccountCommands.Recover);
            await host.Database.WaitForLocksAsync(2);
        }

        Assert.Equal(HttpStatusCode.OK, (await signIn).Status);
        await recovery;
        Assert.Equal(HttpStatusCode.Unauthorized, await visitor.ReadAsync());
    }

    [Theory]
    [InlineData(Role.Viewer)]
    [InlineData(Role.Editor)]
    public async Task OnlyAnAdministratorManagesAccountsAndKeys(Role role)
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        var (visitor, _, id) = await host.AddAsync(administrator, "ada", role);

        Assert.Equal(HttpStatusCode.OK, await visitor.ReadAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.SendAsync("GET", "api/accounts")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.SendAsync("PATCH", $"api/accounts/{id}", new AccountChange(Role.Administrator, null))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.SendAsync("POST", "api/keys", new KeyRequest("x", KeyPurpose.Read, new DateOnly(2026, 6, 1)))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.SendAsync("GET", "api/audit")).Status);
    }

    [Fact]
    public async Task TheLastAdministratorStays()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        var first = await SignInHost.GetIdAsync(administrator, "admin");
        // This one never signed in, so it does not count
        await administrator.SendAsync("POST", "api/accounts", new AccountRequest("later", Role.Administrator));

        Assert.Equal(HttpStatusCode.Conflict, (await administrator.SendAsync("PATCH", $"api/accounts/{first}", new AccountChange(null, true))).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await administrator.SendAsync("PATCH", $"api/accounts/{first}", new AccountChange(Role.Viewer, null))).Status);

        var (other, _, second) = await host.AddAsync(administrator, "ada", Role.Administrator);
        var answers = await Task.WhenAll(
            administrator.SendAsync("PATCH", $"api/accounts/{second}", new AccountChange(null, true)),
            other.SendAsync("PATCH", $"api/accounts/{first}", new AccountChange(null, true)));

        Assert.Single(answers, x => x.Status == HttpStatusCode.NoContent);
        Assert.Equal(1L, await host.Database.ReadAsync<long>("SELECT count(*) FROM accounts WHERE NOT \"IsBlocked\" AND \"Role\" = 'Administrator' AND \"LastSignIn\" IS NOT NULL"));
    }

    [Fact]
    public async Task AKeyDoesOnlyWhatItIsFor()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        var read = new Visitor(host.Client) { Key = (await CreateKeyAsync(administrator, KeyPurpose.Read)).Key };
        var upload = new Visitor(host.Client) { Key = (await CreateKeyAsync(administrator, KeyPurpose.Upload)).Key };

        Assert.Equal(HttpStatusCode.OK, await read.ReadAsync());
        Assert.Equal(HttpStatusCode.Forbidden, await upload.ReadAsync());
        foreach (var visitor in new[] { read, upload })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await visitor.SendAsync("GET", "api/session")).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await visitor.SendAsync("GET", "api/keys")).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await visitor.SendAsync("POST", "api/keys", new KeyRequest("x", KeyPurpose.Read, new DateOnly(2026, 6, 1)))).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await visitor.SendAsync("GET", "api/accounts")).Status);

            // A bad key does not fall back to the cookie of a person
            visitor.Cookie = administrator.Cookie;
            Assert.Equal(HttpStatusCode.Forbidden, (await visitor.SendAsync("GET", "api/accounts")).Status);
        }
    }

    [Fact]
    public async Task AKeyEndsOnItsDayOrWhenItIsRevoked()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, app) = await host.SignInFirstAsync();
        var (first, second) = (await CreateKeyAsync(administrator, KeyPurpose.Read), await CreateKeyAsync(administrator, KeyPurpose.Read));
        var (one, two) = (new Visitor(host.Client) { Key = first.Key }, new Visitor(host.Client) { Key = second.Key });
        Assert.Equal(HttpStatusCode.OK, await one.ReadAsync());
        Assert.Equal(HttpStatusCode.OK, await two.ReadAsync());

        await administrator.SendAsync("DELETE", $"api/keys/{first.Info.Id}");

        Assert.Equal(HttpStatusCode.Unauthorized, await one.ReadAsync());
        Assert.Equal(HttpStatusCode.OK, await two.ReadAsync());
        var infos = await administrator.GetAsync<IReadOnlyList<KeyInfo>>("GET", "api/keys");
        Assert.NotNull(infos.Single(x => x.Id == second.Info.Id).LastUsedAt);
        Assert.NotNull(infos.Single(x => x.Id == first.Info.Id).RevokedAt);

        host.Time.Now = second.Info.ExpiresAt;
        Assert.Equal(HttpStatusCode.Unauthorized, await two.ReadAsync());
        Assert.NotNull(app);
    }

    [Theory]
    [InlineData("2026-01-01")]
    [InlineData("2025-06-01")]
    [InlineData("2027-01-02")]
    [InlineData("0001-01-01")]
    public async Task AKeyNeedsAnEndWithinAYear(string end)
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();

        var (status, _) = await administrator.SendAsync("POST", "api/keys", new KeyRequest("pipeline", KeyPurpose.Upload, DateOnly.Parse(end, System.Globalization.CultureInfo.InvariantCulture)));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Empty(await administrator.GetAsync<IReadOnlyList<KeyInfo>>("GET", "api/keys"));
    }

    [Theory]
    [InlineData(null, 90)]
    [InlineData("7", 7)]
    public async Task TheAuditLogKeepsTheDaysThatWereSet(string? option, int days)
    {
        await using var host = await SignInHost.StartAsync(option == null ? [] : ["--audit-days", option]);
        var (first, app) = await host.SignInFirstAsync();
        Assert.Equal(days, (await first.GetAsync<AuditPage>("GET", "api/audit")).KeptDays);
        var maintenance = host.Services.GetRequiredService<Maintenance>();
        var old = await host.Database.ReadAsync<long>("SELECT count(*) FROM audit_entries");

        host.Time.Now += TimeSpan.FromDays(days);
        await maintenance.RunOnceAsync(Token);
        Assert.Equal(old, await host.Database.ReadAsync<long>("SELECT count(*) FROM audit_entries"));

        await host.CreateVisitor().SignInAsync("admin", SignInHost.Password, app.GetCode());
        host.Time.Now += TimeSpan.FromMinutes(1);
        await maintenance.RunOnceAsync(Token);
        Assert.Equal(1L, await host.Database.ReadAsync<long>("SELECT count(*) FROM audit_entries"));
        Assert.Equal(1L, await host.Database.ReadAsync<long>("SELECT count(*) FROM sessions"));
    }

    [Fact]
    public async Task AnAccountThatNobodyUsesIsBlockedButNotTheLastAdministrator()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        await host.AddAsync(administrator, "ada", Role.Viewer);
        host.Time.Now += TimeSpan.FromDays(1);
        await host.AddAsync((await SignInAgainAsync(host)).Visitor, "bob", Role.Viewer);

        host.Time.Now += TimeSpan.FromDays(89.5);
        await host.Services.GetRequiredService<Maintenance>().RunOnceAsync(Token);
        Assert.Equal("ada", await host.Database.ReadAsync<string>("SELECT string_agg(\"UserName\", ',') FROM accounts WHERE \"IsBlocked\""));

        // Unblocking gives it time to be used
        var (again, _) = await SignInAgainAsync(host, "copper lantern under willow");
        await again.SendAsync("PATCH", $"api/accounts/{await SignInHost.GetIdAsync(again, "ada")}", new AccountChange(null, false));
        await host.Services.GetRequiredService<Maintenance>().RunOnceAsync(Token);
        Assert.Equal(0L, await host.Database.ReadAsync<long>("SELECT count(*) FROM accounts WHERE \"IsBlocked\""));

        host.Time.Now += TimeSpan.FromDays(500);
        await host.Services.GetRequiredService<Maintenance>().RunOnceAsync(Token);
        Assert.Equal("admin", await host.Database.ReadAsync<string>("SELECT string_agg(\"UserName\", ',') FROM accounts WHERE NOT \"IsBlocked\""));
    }

    [Fact]
    public async Task WhatWasDoneIsInTheAuditLog()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        var (visitor, _, id) = await host.AddAsync(administrator, "ada", Role.Viewer);
        await visitor.SendAsync("DELETE", "api/session");
        await host.CreateVisitor().SignInAsync("ada", NewPassword, null);
        await administrator.SendAsync("PATCH", $"api/accounts/{id}", new AccountChange(Role.Editor, true));
        await administrator.SendAsync("DELETE", $"api/keys/{(await CreateKeyAsync(administrator, KeyPurpose.Upload)).Info.Id}");

        var lines = (await administrator.GetAsync<AuditPage>("GET", "api/audit")).Lines;

        Assert.Equal(
            [
                "Vardhall: Set up the database, with the first administrator admin",
                "admin: Chose a password and an authenticator app ",
                "admin: Signed in ",
                "admin: Created an account, Viewer ada",
                "ada: Chose a password and an authenticator app ",
                "ada: Signed in ",
                "ada: Signed out ",
                "ada: Sign-in refused, wrong password ",
                "admin: Changed the role from Viewer to Editor ada",
                "admin: Blocked an account ada",
                "admin: Created a key, Upload pipeline",
                "admin: Revoked a key pipeline",
            ],
            lines.Reverse().Select(x => $"{x.Actor}: {x.Action} {x.Subject}"));
        Assert.All(lines.Where(x => x.Action.StartsWith("Sign", StringComparison.Ordinal) && (x.Action != "Signed out")), x => Assert.Equal("local", x.Provider));
    }

    [Theory]
    [InlineData("127.0.0.1/32", "198.51.100.7", "198.51.100.7")]
    [InlineData("127.0.0.1/32", "::ffff:198.51.100.7", "198.51.100.7")]
    [InlineData("127.0.0.1/32", "2001:db8::7", "2001:db8::7")]
    // What the client wrote itself comes first. The last one is from the proxy
    [InlineData("127.0.0.1/32", "203.0.113.9, 198.51.100.7", "198.51.100.7")]
    [InlineData("127.0.0.1/32,192.0.2.0/24", "203.0.113.9, 198.51.100.7, 192.0.2.10", "198.51.100.7")]
    [InlineData("192.0.2.0/24", "198.51.100.7", "127.0.0.1")]
    [InlineData("", "198.51.100.7", "127.0.0.1")]
    public async Task ARefusedSignInSaysWhereItCameFrom(string network, string header, string expected)
    {
        await using var host = await SignInHost.StartAsync("--proxy-network", network, "--sign-in", "local,invented");
        await host.SignInFirstAsync();
        var visitor = host.CreateVisitor();
        visitor.Address = header;

        await visitor.SignInAsync("admin", NewPassword, null);
        await visitor.SignInAsync("nobody", NewPassword, null);
        await visitor.SendAsync("POST", "api/sign-in/invented", new InventedProvider.InventedPerson("subject-1", "", ""));

        Assert.Equal(3L, await host.Database.ReadAsync<long>("SELECT count(*) FROM audit_entries WHERE \"Action\" LIKE 'Sign-in refused%'"));
        Assert.Equal(expected, await host.Database.ReadAsync<string>("SELECT string_agg(DISTINCT \"Address\", ' ') FROM audit_entries"));
        Assert.Equal(3L, await host.Database.ReadAsync<long>("SELECT count(*) FROM audit_entries WHERE \"Address\" IS NOT NULL"));
        Assert.Equal(network.Length == 0 ? 1 : 0, host.Lines.Count(x => x.Contains("do not name", StringComparison.Ordinal)));
    }

    private static async Task<(Visitor Visitor, string Token)> SignInAgainAsync(SignInHost host, string password = NewPassword)
    {
        var token = (await host.RunAsync(AccountCommands.Recover)).Split('#')[1].Trim();
        var visitor = host.CreateVisitor();
        await visitor.GetAsync<SignInAnswer>("POST", "api/link", new LinkUse(token));
        await visitor.SetUpAsync(password);
        return (visitor, token);
    }

    private static Task<KeyCreated> CreateKeyAsync(Visitor administrator, KeyPurpose purpose) =>
        administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest("pipeline", purpose, new DateOnly(2026, 6, 1)));

    private static Task RunAsync(TestDatabase database, params string[] args) =>
        AccountCommands.RunAsync([.. args, "--VARDHALL_DATABASE", database.ConnectionString], TextWriter.Null, null, Token);
}
