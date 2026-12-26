namespace Yextly.Vardhall.EndOfLifePlugin;

internal static partial class Log
{
    [LoggerMessage(Level = LogLevel.Information, Message = "The support dates of {Count} products were downloaded.")]
    public static partial void Downloaded(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "The support dates did not change.")]
    public static partial void NotChanged(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The support dates were not updated. {Reason}")]
    public static partial void NotUpdated(ILogger logger, string reason);
}
