using System.Text.RegularExpressions;
using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Collector.Connection;

/// <summary>Reads the address and the key of a server, from what the user gave to the command.</summary>
internal static partial class ConnectionSettings
{
    /// <param name="server">Its name, for the messages.</param>
    /// <param name="address">What the user typed.</param>
    public static Uri ParseAddress(string server, string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || (uri.Scheme is not ("https" or "http")))
        {
            throw new HubException($"The address of {server} has to start with https:// or http://.");
        }

        // The address is part of the messages, so a password in it would end in a log
        return (uri.UserInfo.Length > 0) || (uri.Query.Length > 0) || (uri.Fragment.Length > 0)
            ? throw new HubException($"The address of {server} cannot have a user name, a password, a query or a fragment.")
            : uri;
    }

    public static string ReadKey(string variable)
    {
        // A key read from a file often ends with a new line
        var key = Environment.GetEnvironmentVariable(variable)?.Trim();
        return !string.IsNullOrEmpty(key) && key.All(x => x is > ' ' and <= '~')
            ? key
            : throw new HubException($"The environment variable {variable} has no valid API key.");
    }

    /// <summary>The message without a password. .NET repeats the whole address of a proxy that refuses a request. LogText of the plugins does the same for their logs.</summary>
    public static string GetMessage(Exception exception) => exception switch
    {
        // The address has the password, in a form that cannot always be recognized
        HttpRequestException { HttpRequestError: HttpRequestError.ProxyTunnelError, StatusCode: { } status } => $"The proxy refused the request with the status {(int)status}.",
        HttpRequestException { HttpRequestError: HttpRequestError.ProxyTunnelError } => exception.InnerException == null ? "The proxy could not be used." : $"The proxy could not be used. {GetMessage(exception.InnerException)}",
        _ => UserInformation().Replace(exception.Message, "(hidden)@"),
    };

    [GeneratedRegex(@"(?<=://)[^/\s]*@", RegexOptions.CultureInvariant)]
    private static partial Regex UserInformation();
}
