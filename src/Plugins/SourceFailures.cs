using System.Net;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Plugins;

/// <summary>Says why a source could not be read, without its address and its words.</summary>
public static class SourceFailures
{
    /// <summary>Where a call that fails has the cause.</summary>
    public const string TrailerName = "vardhall-source-failure-bin";

    /// <param name="source">Its name, for people.</param>
    /// <param name="exception">What the request ended with. Null when only the status is known.</param>
    /// <param name="status">What the source answered. Null when there was no answer.</param>
    /// <param name="attemptedAt">When it was asked.</param>
    /// <param name="nextAttemptAt">Until then it is not asked again. Null when it is asked at every call.</param>
    public static SourceFailure Create(string source, Exception? exception, HttpStatusCode? status, DateTimeOffset attemptedAt, DateTimeOffset? nextAttemptAt = null)
    {
        var failure = new SourceFailure { Source = source, Kind = FindKind(exception, status), AttemptedAt = attemptedAt.ToTimestamp(), NextAttemptAt = nextAttemptAt?.ToTimestamp() };
        if (status is { } code)
        {
            failure.HttpStatus = (int)code;
        }

        return failure;
    }

    /// <returns>Null when the plugin gave no cause, or none that can be read.</returns>
    public static SourceFailure? Read(Metadata trailers)
    {
        ArgumentNullException.ThrowIfNull(trailers);

        try
        {
            return trailers.GetValueBytes(TrailerName) is { } content ? SourceFailure.Parser.ParseFrom(content) : null;
        }
        catch (InvalidProtocolBufferException)
        {
            // The failure itself is still shown
            return null;
        }
    }

    private static SourceFailureKind FindKind(Exception? exception, HttpStatusCode? status) => exception switch
    {
        // Before the status, because it can be the one of the proxy
        HttpRequestException { HttpRequestError: HttpRequestError.ProxyTunnelError } => SourceFailureKind.Proxy,
        _ when status == HttpStatusCode.ProxyAuthenticationRequired => SourceFailureKind.Proxy,
        _ when status != null => SourceFailureKind.HttpStatus,
        OperationCanceledException => SourceFailureKind.Timeout,
        HttpRequestException request => request.HttpRequestError switch
        {
            HttpRequestError.NameResolutionError => SourceFailureKind.NameNotFound,
            HttpRequestError.SecureConnectionError => SourceFailureKind.NoSecureConnection,
            HttpRequestError.InvalidResponse or HttpRequestError.HttpProtocolError or HttpRequestError.ConfigurationLimitExceeded => SourceFailureKind.UnusableAnswer,
            // Also when the connection ends too early, as a proxy or a firewall can do it
            _ => SourceFailureKind.NoConnection,
        },
        _ => SourceFailureKind.UnusableAnswer,
    };
}
