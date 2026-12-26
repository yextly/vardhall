using System.Net;

namespace Yextly.Vardhall.Collector.DependencyTrack;

/// <summary>Dependency-Track did not do what was asked. The message is shown to the user as it is.</summary>
internal sealed class HubException : Exception
{
    public HubException(string message)
        : base(message)
    {
    }

    public HubException(string message, HttpStatusCode statusCode)
        : base(message)
    {
        StatusCode = statusCode;
    }

    public HubException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>What Dependency-Track answered. Null when there was no usable answer.</summary>
    public HttpStatusCode? StatusCode { get; }

    /// <summary>Only this project was refused, so the next one can still work.</summary>
    public bool ConcernsOneProject => StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict or HttpStatusCode.BadRequest;

    // An untrusted certificate does not change by itself, and an answer that is not from Dependency-Track means a wrong address
    private bool IsConnectionFailure => InnerException is HttpRequestException { HttpRequestError: not HttpRequestError.SecureConnectionError } or TaskCanceledException;

    /// <summary>The same request can work a moment later. A conflict is one of these, because uploads at the same time can disturb each other.</summary>
    public bool CanPassByItself => IsConnectionFailure || StatusCode is HttpStatusCode.Conflict or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError;
}
