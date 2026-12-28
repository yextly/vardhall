using Microsoft.Extensions.Logging;

namespace Yextly.Vardhall.Plugins;

internal static partial class Log
{
    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} entries of {Source} were downloaded.")]
    public static partial void Downloaded(ILogger logger, string source, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Source} did not change.")]
    public static partial void NotChanged(ILogger logger, string source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "What {Source} gives was not updated. {Reason}")]
    public static partial void NotUpdated(ILogger logger, string source, string reason);
}
