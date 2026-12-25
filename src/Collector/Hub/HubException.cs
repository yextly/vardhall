using System.Net;

namespace Yextly.Vardhall.Collector.Hub;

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
}
