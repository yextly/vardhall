using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.DependencyTrackPlugin;
using Yextly.Vardhall.Plugins;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>The real plugin for Dependency-Track, in front of a fake one.</summary>
internal sealed class SourcePlugin : IAsyncDisposable
{
    public const string SourceKey = "odt_secret-key-of-the-tests";
    public const string SourceAddress = "http://hub.internal.example.com";

    /// <summary>Between Vardhall and all the plugins.</summary>
    public const string Key = "invented-key-of-the-plugins-for-the-tests";

    private readonly HttpClient _client;
    private readonly WebApplication _app;

    /// <summary>Other plugins of the tests need it too, and any of them can be the first.</summary>
    [ModuleInitializer]
    internal static void SetKeys()
    {
        Environment.SetEnvironmentVariable(PluginServer.KeyVariable, Key);
        // Not needed to connect, but to keep it out of the log
        Environment.SetEnvironmentVariable(DependencyTrackConnection.KeyVariable, SourceKey);
    }

    private SourcePlugin(FakeHub hub, ILoggerProvider log)
    {
        _client = new HttpClient(hub, disposeHandler: false);
        _app = PluginWebHost.Create(["--urls", "http://127.0.0.1:0", "--dependency-track", SourceAddress], services =>
        {
            var client = new DependencyTrackClient(_client, new Uri(SourceAddress), SourceKey);
            services.AddSingleton(client);
            services.AddSingleton<IHub>(new DependencyTrackHub(client));
            services.AddLogging(x => x.ClearProviders().AddProvider(log));
        });
    }

    public string Address { get; private set; } = "";

    public static async Task<SourcePlugin> StartAsync(FakeHub hub, ILoggerProvider log)
    {
        var plugin = new SourcePlugin(hub, log);
        await plugin._app.StartAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        plugin.Address = plugin._app.Urls.Single();
        return plugin;
    }

    /// <summary>Nothing answers at its address any more.</summary>
    public Task StopAsync() => _app.StopAsync(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync().ConfigureAwait(false);
        _client.Dispose();
    }
}
