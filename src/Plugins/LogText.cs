using System.Text.RegularExpressions;

namespace Yextly.Vardhall.Plugins;

/// <summary>Prepares the message of a failure for the log.</summary>
internal static partial class LogText
{
    /// <summary>The message without a password. .NET repeats the whole address of a proxy that refuses a request. ConnectionSettings of the collector does the same for the command.</summary>
    public static string GetMessage(Exception exception) => exception switch
    {
        // The address has the password, in a form that cannot always be recognized
        HttpRequestException { HttpRequestError: HttpRequestError.ProxyTunnelError, StatusCode: { } status } => $"The proxy refused the request with the status {(int)status}.",
        HttpRequestException { HttpRequestError: HttpRequestError.ProxyTunnelError } => "The proxy could not be used.",
        _ => UserInformation().Replace(exception.Message, "(hidden)@"),
    };

    [GeneratedRegex(@"(?<=://)[^/\s]*@", RegexOptions.CultureInvariant)]
    private static partial Regex UserInformation();
}
