using System.Security.Cryptography;
using System.Text;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.Extensions.Logging;

namespace Yextly.Vardhall.Plugins;

/// <summary>Answers only to who has the key, and lets no detail of a failure out.</summary>
internal sealed partial class PluginInterceptor(PluginKey key, ILogger<PluginInterceptor> logger) : Interceptor
{
    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(TRequest request, ServerCallContext context, UnaryServerMethod<TRequest, TResponse> continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);

        CheckKey(context);
        try
        {
            return await continuation(request, context).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not RpcException && !context.CancellationToken.IsCancellationRequested)
        {
            throw Translate(ex, context.Method);
        }
    }

    public override async Task ServerStreamingServerHandler<TRequest, TResponse>(TRequest request, IServerStreamWriter<TResponse> responseStream, ServerCallContext context, ServerStreamingServerMethod<TRequest, TResponse> continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);

        CheckKey(context);
        try
        {
            await continuation(request, responseStream, context).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not RpcException && !context.CancellationToken.IsCancellationRequested)
        {
            throw Translate(ex, context.Method);
        }
    }

    public override async Task<TResponse> ClientStreamingServerHandler<TRequest, TResponse>(IAsyncStreamReader<TRequest> requestStream, ServerCallContext context, ClientStreamingServerMethod<TRequest, TResponse> continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);

        CheckKey(context);
        try
        {
            return await continuation(requestStream, context).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not RpcException && !context.CancellationToken.IsCancellationRequested)
        {
            throw Translate(ex, context.Method);
        }
    }

    // The contract has no call of this kind. Without this, a plugin that adds one would answer without a key
    public override Task DuplexStreamingServerHandler<TRequest, TResponse>(IAsyncStreamReader<TRequest> requestStream, IServerStreamWriter<TResponse> responseStream, ServerCallContext context, DuplexStreamingServerMethod<TRequest, TResponse> continuation) =>
        throw new RpcException(new Status(StatusCode.Unimplemented, ""));

    private void CheckKey(ServerCallContext context)
    {
        const string Scheme = "Bearer ";

        var given = context.RequestHeaders.GetValue("authorization");
        if ((given?.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase) != true) || !key.Matches(given[Scheme.Length..]))
        {
            throw new RpcException(new Status(StatusCode.Unauthenticated, "The key of the plugin is missing or wrong."));
        }
    }

    private RpcException Translate(Exception exception, string method)
    {
        LogFailure(method, LogText.GetMessage(exception.InnerException ?? exception));
        return exception is PluginException problem
            ? new RpcException(new Status(problem.CanPassByItself ? StatusCode.Unavailable : StatusCode.FailedPrecondition, problem.Message), CreateTrailers(problem))
            : new RpcException(new Status(StatusCode.Internal, "The plugin failed. Its log says why."));
    }

    private static Metadata CreateTrailers(PluginException exception) =>
        exception.Failure is { } failure ? new Metadata { { SourceFailures.TrailerName, failure.ToByteArray() } } : [];

    [LoggerMessage(Level = LogLevel.Error, Message = "{Method} failed. {Reason}")]
    private partial void LogFailure(string method, string reason);
}

/// <summary>What Vardhall has to send with every call.</summary>
internal sealed class PluginKey
{
    /// <summary>Long enough that nobody can guess it, whatever it is made of.</summary>
    public const int MinimumLength = 32;

    private readonly byte[] _hash;

    public PluginKey(string key) => _hash = Hash(key);

    // Hashed, so the time of the comparison says nothing about the key, not even its length
    public bool Matches(string given) => CryptographicOperations.FixedTimeEquals(_hash, Hash(given));

    private static byte[] Hash(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));
}
