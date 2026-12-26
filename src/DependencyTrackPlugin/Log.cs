namespace Yextly.Vardhall.DependencyTrackPlugin;

internal static partial class Log
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Dependency-Track was not read completely. {Reason}")]
    public static partial void PartlyRead(ILogger logger, string reason);
}
