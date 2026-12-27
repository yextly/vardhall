using System.Net;

namespace Yextly.Vardhall.Collector.DependencyTrack;

/// <summary>Dependency-Track, or Vardhall in front of it, did not do what was asked. The message is shown to the user as it is.</summary>
internal sealed class HubException : Exception
{
    public HubException(string message)
        : base(message)
    {
    }

    public HubException(string message, HttpStatusCode statusCode, string reason = "")
        : base(message)
    {
        StatusCode = statusCode;
        Reason = reason;
    }

    public HubException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>What Dependency-Track answered. Null when there was no usable answer.</summary>
    public HttpStatusCode? StatusCode { get; }

    /// <summary>The words of Dependency-Track alone, without its address and the key. Empty when it gave no reason.</summary>
    public string Reason { get; } = "";

    /// <summary>A list came without some of its items, for example because it changed while it was read.</summary>
    public bool IsIncomplete { get; init; }

    /// <summary>Only this project was refused, so the next one can still work.</summary>
    public bool ConcernsOneProject => StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict or HttpStatusCode.BadRequest;

    // An untrusted certificate does not change by itself, and an answer that is not from Dependency-Track means a wrong address
    private bool IsConnectionFailure => InnerException is HttpRequestException { HttpRequestError: not HttpRequestError.SecureConnectionError } or TaskCanceledException;

    /// <summary>The same request can work a moment later. A conflict is one of these, because uploads at the same time can disturb each other.</summary>
    public bool CanPassByItself => IsConnectionFailure || StatusCode is HttpStatusCode.Conflict or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError;

    /// <summary>Says what went wrong without the address and the words of Dependency-Track. Those go to the log only.</summary>
    public string Describe(string permission) => StatusCode switch
    {
        HttpStatusCode.Unauthorized => "Dependency-Track does not accept the API key of this host.",
        HttpStatusCode.Forbidden => $"The API key of this host needs the permission {permission}.",
        { } code => $"Dependency-Track answered with the error {(int)code}.",
        null when CanPassByItself => "Dependency-Track cannot be reached.",
        null when IsIncomplete => "Dependency-Track sent only a part of a list.",
        null => "The answer of Dependency-Track could not be used. The log of the plugin for Dependency-Track says why.",
    };
}
