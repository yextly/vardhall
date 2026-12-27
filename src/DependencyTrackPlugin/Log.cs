namespace Yextly.Vardhall.DependencyTrackPlugin;

internal static partial class Log
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Dependency-Track was not read completely. {Reason}")]
    public static partial void PartlyRead(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dependency-Track refused a change. {Reason}")]
    public static partial void Refused(ILogger logger, string reason);
}
