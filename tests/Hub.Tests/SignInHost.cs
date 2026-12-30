using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>The real host with accounts, on a real database that was just set up.</summary>
internal sealed class SignInHost : IAsyncDisposable, ILoggerProvider, ILogger
{
    public const string Password = "violet kettle drifts north";

    private readonly string _folder = Directory.CreateTempSubdirectory("vardhall-").FullName;
    private WebApplication? _app;
    private SourcePlugin? _plugin;
    private int _visitors;

    private SignInHost(TestDatabase database)
    {
        Database = database;
    }

    public FakeHub Hub { get; } = new();

    public ManualTime Time { get; } = new();

    public TestDatabase Database { get; }

    public HttpClient Client { get; private set; } = null!;

    public string PluginAddress => _plugin!.Address;

    public IServiceProvider Services => _app!.Services;

    public ConcurrentQueue<string> Lines { get; } = [];

    public StatementCounter Statements { get; } = new();

    public string FirstPassword { get; private set; } = "";

    public static async Task<SignInHost> StartAsync(params string[] options)
    {
        var host = new SignInHost(await TestDatabase.CreateAsync().ConfigureAwait(false));
        try
        {
            await host.RunSetUpAsync().ConfigureAwait(false);
            host.FirstPassword = (await File.ReadAllTextAsync(host.PasswordFile).ConfigureAwait(false)).Trim();
            await host.StartAsync(options, TestContext.Current.CancellationToken).ConfigureAwait(false);
            return host;
        }
        catch
        {
            await host.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public string PasswordFile => Path.Combine(_folder, "password");

    public Task<string> RunSetUpAsync() => RunAsync(AccountCommands.SetUp, "--password-file", PasswordFile);

    public async Task<string> RunAsync(params string[] args)
    {
        using var output = new StringWriter();
        await AccountCommands.RunAsync([.. args, "--VARDHALL_DATABASE", Database.ConnectionString], output, x => x.AddSingleton<TimeProvider>(Time), TestContext.Current.CancellationToken).ConfigureAwait(false);
        return output.ToString();
    }

    /// <summary>Everybody has a computer in a network of their own.</summary>
    public Visitor CreateVisitor() => new(Client, Time) { Address = $"2001:db8:{Interlocked.Increment(ref _visitors):x}::1" };

    /// <summary>The first administrator, after the first sign-in.</summary>
    public async Task<(Visitor Visitor, AuthenticatorApp App)> SignInFirstAsync()
    {
        var visitor = CreateVisitor();
        await visitor.GetAsync<SignInAnswer>("POST", "api/sign-in/local", new PasswordSignIn(InstallationService.FirstAdministrator, FirstPassword, null)).ConfigureAwait(false);
        return (visitor, await visitor.SetUpAsync(Password).ConfigureAwait(false));
    }

    /// <summary>Somebody who opened the personal link that the administrator gave.</summary>
    public async Task<(Visitor Visitor, AuthenticatorApp App, Guid Id)> AddAsync(Visitor administrator, string name, Role role)
    {
        var link = await administrator.GetAsync<PersonalLinkInfo>("POST", "api/accounts", new AccountRequest(name, role)).ConfigureAwait(false);
        var visitor = CreateVisitor();
        await visitor.GetAsync<SignInAnswer>("POST", "api/link", new LinkUse(link.Address.Split('#')[1])).ConfigureAwait(false);
        var app = await visitor.SetUpAsync(Password).ConfigureAwait(false);
        return (visitor, app, await GetIdAsync(administrator, name).ConfigureAwait(false));
    }

    public static async Task SetLimitsAsync(Visitor administrator, params (string Name, decimal Value)[] limits)
    {
        var (status, body) = await SendLimitsAsync(administrator, limits).ConfigureAwait(false);
        Assert.True(status == System.Net.HttpStatusCode.NoContent, $"{status} {body}");
    }

    public static async Task<(System.Net.HttpStatusCode Status, string Body)> SendLimitsAsync(Visitor administrator, params (string Name, decimal Value)[] limits)
    {
        var version = (await administrator.GetAsync<Answer<LimitList>>("GET", "api/limits").ConfigureAwait(false)).Content.Version;
        return await administrator.SendAsync("PUT", "api/limits", new LimitChange(version, limits.ToDictionary(x => x.Name, x => x.Value))).ConfigureAwait(false);
    }

    public static async Task<Guid> GetIdAsync(Visitor administrator, string name) =>
        (await administrator.GetAsync<IReadOnlyList<AccountInfo>>("GET", "api/accounts").ConfigureAwait(false)).Single(x => x.UserName == name).Id;

    public async Task UseAsync(Func<IServiceProvider, Task> action)
    {
        await using var scope = Services.CreateAsyncScope();
        await action(scope.ServiceProvider).ConfigureAwait(false);
    }

    public Task LinkAsync(Guid account, string subject) => UseAsync(async x =>
    {
        var accounts = x.GetRequiredService<UserManager<Account>>();
        var result = await accounts.AddLoginAsync((await accounts.FindByIdAsync(account.ToString()).ConfigureAwait(false))!, new UserLoginInfo("invented", subject, null)).ConfigureAwait(false);
        Assert.True(result.Succeeded);
    });

    public ILogger CreateLogger(string categoryName) => this;

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Lines.Enqueue($"{formatter(state, exception)} {exception}");

    public void Dispose()
    {
        // The host disposes its log. The rest is in DisposeAsync
    }

    public async ValueTask DisposeAsync()
    {
        Client?.Dispose();
        if (_app != null)
        {
            await _app.DisposeAsync().ConfigureAwait(false);
        }

        if (_plugin != null)
        {
            await _plugin.DisposeAsync().ConfigureAwait(false);
        }

        Hub.Dispose();
        Directory.Delete(_folder, recursive: true);
        await Database.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>As if the container was replaced. The database and the plugin stay.</summary>
    public async Task RestartAsync(params string[] options)
    {
        Client.Dispose();
        await _app!.DisposeAsync().ConfigureAwait(false);
        await StartAsync(options, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    public Task StopPluginAsync() => _plugin!.StopAsync();

    private async Task StartAsync(string[] options, CancellationToken cancellationToken)
    {
        _plugin ??= await SourcePlugin.StartAsync(Hub, this).ConfigureAwait(false);
        _app = WebHost.Create(["--urls", "http://127.0.0.1:0", "--plugins", _plugin.Address, "--VARDHALL_DATABASE", Database.ConnectionString, "--proxy-network", "127.0.0.1/32", .. options], services =>
        {
            services.AddSingleton<TimeProvider>(Time);
            services.AddSingleton<ISignInProvider, InventedProvider>();
            services.ConfigureDbContext<VardhallDbContext>(x => x.AddInterceptors(Statements));
            services.AddLogging(x => x.ClearProviders().AddProvider(this));
        });
        await _app.StartAsync(cancellationToken).ConfigureAwait(false);
        // It would work in the middle of a test. A test asks for its rounds
        await _app.Services.GetRequiredService<LinkWorker>().StopAsync(cancellationToken).ConfigureAwait(false);
        Client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri(_app.Urls.Single()) };
    }
}
