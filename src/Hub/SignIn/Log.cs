namespace Yextly.Vardhall.Hub.SignIn;

internal static partial class Log
{
    [LoggerMessage(Level = LogLevel.Error, Message = "The database of the accounts did not answer.")]
    public static partial void DatabaseFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Test mode is on, so a password alone is enough to sign in. Never use it for real data. --{Option} turned it on.")]
    public static partial void TestModeIsOn(ILogger logger, string option);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A request came through a proxy that the settings do not name, so everybody behind it counts as one client. Name its network with --{Option}. This is reported only once.")]
    public static partial void ProxyIsNotNamed(ILogger logger, string option);
}
