using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>A <see cref="TestHost"/> where every key does everything that a key can do. What each kind of key opens is tested with <see cref="SignInHost"/>.</summary>
internal sealed class CommandHost : IAsyncDisposable
{
    private readonly TestHost _host;

    private CommandHost(TestHost host)
    {
        _host = host;
    }

    public FakeHub Hub => _host.Hub;

    public SourcePlugin Plugin => _host.Plugin;

    public ManualTime Time => _host.Time;

    public HttpClient Client => _host.Client;

    public IServiceProvider Services => _host.Services;

    public IEnumerable<string> Lines => _host.Lines;

    /// <param name="plugins">The addresses of more plugins.</param>
    public static Task<CommandHost> StartAsync(params string[] plugins) => StartWithAsync(_ => { }, plugins);

    /// <param name="configure">Changes the services.</param>
    /// <param name="plugins">The addresses of more plugins.</param>
    public static async Task<CommandHost> StartWithAsync(Action<IServiceCollection> configure, params string[] plugins) =>
        new(await TestHost.StartWithAsync(plugins, services => configure(services
            .AddTransient<AnyKeyHandler>()
            .PostConfigure<AuthenticationOptions>(x => x.Schemes.Single().HandlerType = typeof(AnyKeyHandler)))).ConfigureAwait(false));

    /// <summary>What the commands use to talk to the hub.</summary>
    public VardhallClient CreateClient() => new(Client, Client.BaseAddress!, "invented-key");

    public Task StopAsync() => _host.StopAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    private sealed class AnyKeyHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var purposes = Enum.GetValues<KeyPurpose>().Select(x => Access.CreateKey("Tests", x).Identities.Single());
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(purposes), SessionHandler.Scheme)));
        }
    }
}
