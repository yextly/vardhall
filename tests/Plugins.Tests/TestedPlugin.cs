using System.Collections.Concurrent;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Logging;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Plugins.Tests;

/// <summary>A running plugin, with a source that can be made to fail.</summary>
internal sealed class TestedPlugin : IAsyncDisposable
{
    public const string Key = "invented-key-of-the-plugin-for-the-tests";

    private readonly WebApplication _app;
    private readonly GrpcChannel _channel;

    static TestedPlugin() => Environment.SetEnvironmentVariable(PluginServer.KeyVariable, $"{Key}\n");

    private TestedPlugin(WebApplication app)
    {
        _app = app;
        _channel = GrpcChannel.ForAddress(app.Urls.Single());
    }

    /// <summary>The next requests to the source fail.</summary>
    public required Action Fail { get; init; }

    /// <summary>The next requests to the source wait until they are given up. Completed when one was.</summary>
    public required Func<Task> Block { get; init; }

    /// <summary>What no answer may contain.</summary>
    public required IReadOnlyList<string> Secrets { get; init; }

    public PluginHost.PluginHostClient Host => new(_channel);

    public Inventory.InventoryClient Inventory => new(_channel);

    public CveFindings.CveFindingsClient Findings => new(_channel);

    public Lifecycle.LifecycleClient Lifecycle => new(_channel);

    public Fixes.FixesClient Fixes => new(_channel);

    public Platforms.PlatformsClient Platforms => new(_channel);

    public static Metadata Headers(string key = Key) => new() { { "authorization", $"Bearer {key}" } };

    public static string[] Options { get; } = ["--urls", "http://127.0.0.1:0"];

    public static async Task<TestedPlugin> StartAsync(WebApplication app, Action fail, Func<Task> block, params string[] secrets)
    {
        await app.StartAsync(TestContext.Current.CancellationToken);
        return new TestedPlugin(app) { Fail = fail, Block = block, Secrets = [Key, .. secrets] };
    }

    /// <summary>An SBOM of an application with one component.</summary>
    public static byte[] Sbom { get; } = """{ "bomFormat": "CycloneDX", "specVersion": "1.6", "metadata": { "component": { "type": "application", "name": "a" } }, "components": [{ "type": "library", "name": "b" }] }"""u8.ToArray();

    /// <param name="header">Null to leave it out.</param>
    /// <param name="content">The SBOM.</param>
    /// <param name="headers">With the key.</param>
    /// <param name="deadline">When the call is given up.</param>
    public async Task<UploadResult> UploadAsync(UploadHeader? header, byte[] content, Metadata headers, DateTime? deadline = null)
    {
        using var call = Inventory.Upload(headers, deadline, TestContext.Current.CancellationToken);
        try
        {
            if (header != null)
            {
                await call.RequestStream.WriteAsync(new UploadPart { Header = header });
            }

            foreach (var part in content.Chunk(1_000_000))
            {
                await call.RequestStream.WriteAsync(new UploadPart { Content = Google.Protobuf.ByteString.CopyFrom(part) });
            }

            await call.RequestStream.CompleteAsync();
        }
        catch (Exception ex) when (ex is RpcException or InvalidOperationException)
        {
            // The plugin refused before it had everything. The answer says why
        }

        return await call;
    }

    public static async Task<List<T>> ReadAsync<T>(AsyncServerStreamingCall<T> call)
    {
        using (call)
        {
            var result = new List<T>();
            await foreach (var item in call.ResponseStream.ReadAllAsync(TestContext.Current.CancellationToken))
            {
                result.Add(item);
            }

            return result;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _channel.Dispose();
        await _app.DisposeAsync();
    }
}

/// <summary>Keeps what a plugin writes to its log.</summary>
internal sealed class LogLines : ILoggerProvider, ILogger
{
    public ConcurrentQueue<string> All { get; } = [];

    public ILogger CreateLogger(string categoryName) => this;

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => All.Enqueue($"{formatter(state, exception)} {exception}");

    public void Dispose()
    {
    }
}
