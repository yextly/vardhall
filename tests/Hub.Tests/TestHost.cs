using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>The real host on this computer, which reads a real plugin in front of a fake Dependency-Track.</summary>
internal sealed class TestHost : IAsyncDisposable, ILoggerProvider, ILogger
{
    /// <summary>Only a test installation can do this. The tests of the sign-in use <see cref="SignInHost"/>.</summary>
    public static IReadOnlyList<string> WithoutSignIn { get; } = ["--environment", "Development", "--sign-in", "none"];

    private WebApplication? _app;

    private TestHost()
    {
    }

    public FakeHub Hub { get; } = new();

    public SourcePlugin Plugin { get; private set; } = null!;

    public ManualTime Time { get; } = new();

    public HttpClient Client { get; private set; } = null!;

    public IServiceProvider Services => _app!.Services;

    public ConcurrentQueue<string> Lines { get; } = [];

    public static Task<TestHost> StartAsync(params string[] options) => StartWithAsync([], options);

    /// <param name="plugins">The addresses of more plugins.</param>
    /// <param name="options">More options of the host.</param>
    public static Task<TestHost> StartWithAsync(IReadOnlyList<string> plugins, params string[] options) => StartWithAsync(plugins, _ => { }, options);

    public static async Task<TestHost> StartWithAsync(IReadOnlyList<string> plugins, Action<IServiceCollection> configure, params string[] options)
    {
        var host = new TestHost();
        host.Plugin = await SourcePlugin.StartAsync(host.Hub, host).ConfigureAwait(false);
        var app = WebHost.Create(["--urls", "http://127.0.0.1:0", "--plugins", string.Join(',', plugins.Prepend(host.Plugin.Address)), .. WithoutSignIn, .. options], services =>
        {
            services.AddSingleton<TimeProvider>(host.Time);
            services.AddLogging(x => x.ClearProviders().AddProvider(host));
            configure(services);
        });
        host._app = app;
        await app.StartAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        // It would work in the middle of a test. A test asks for its rounds
        await app.Services.GetRequiredService<LinkWorker>().StopAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        host.Client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri(app.Urls.Single()) };
        return host;
    }

    /// <summary>Asks for something that has to work.</summary>
    public async Task<Answer<T>> GetAsync<T>(string address)
    {
        var type = (JsonTypeInfo<Answer<T>>)ApiJsonContext.Default.GetTypeInfo(typeof(Answer<T>))!;
        return (await Client.GetFromJsonAsync($"api/{address}", type, TestContext.Current.CancellationToken).ConfigureAwait(false))!;
    }

    public async Task<(HttpStatusCode Status, string Body)> SendAsync(string address)
    {
        using var response = await Client.GetAsync(new Uri(address, UriKind.Relative), TestContext.Current.CancellationToken).ConfigureAwait(false);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false));
    }

    /// <summary>Stops as a restart does: the requests that have begun get their answer.</summary>
    public Task StopAsync() => _app!.StopAsync(TestContext.Current.CancellationToken);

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
        Client.Dispose();
        await _app!.DisposeAsync().ConfigureAwait(false);
        await Plugin.DisposeAsync().ConfigureAwait(false);
        Hub.Dispose();
    }
}
