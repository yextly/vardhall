using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Web.Tests;

/// <summary>The real host on this computer, in front of a fake hub.</summary>
internal sealed class TestHost : IAsyncDisposable, ILoggerProvider, ILogger
{
    public const string Key = "odt_secret-key-of-the-tests";
    public const string HubAddress = "http://hub.internal.example.com";

    /// <summary>Only a test installation can do this. The tests of the sign-in use <see cref="SignInHost"/>.</summary>
    public static IReadOnlyList<string> WithoutSignIn { get; } = ["--environment", "Development", "--sign-in", "none"];

    private readonly HttpClient _hubClient;
    private WebApplication? _app;

    static TestHost() => Environment.SetEnvironmentVariable(DependencyTrackConnection.KeyVariable, Key);

    private TestHost()
    {
        _hubClient = new HttpClient(Hub, disposeHandler: false);
    }

    public FakeHub Hub { get; } = new();

    public ManualTime Time { get; } = new();

    public HttpClient Client { get; private set; } = null!;

    public ConcurrentQueue<string> Lines { get; } = [];

    public static async Task<TestHost> StartAsync(params string[] options)
    {
        var host = new TestHost();
        var app = WebHost.Create(["--urls", "http://127.0.0.1:0", .. WithoutSignIn, .. options], services =>
        {
            var client = new DependencyTrackClient(host._hubClient, new Uri(HubAddress), Key);
            services.AddSingleton(client);
            services.AddSingleton<IHub>(new DependencyTrackHub(client));
            services.AddSingleton<TimeProvider>(host.Time);
            services.AddLogging(x => x.ClearProviders().AddProvider(host));
        });
        host._app = app;
        await app.StartAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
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
        _hubClient.Dispose();
        Hub.Dispose();
    }
}
