namespace Yextly.Vardhall.Web.SignIn;

internal static partial class Log
{
    [LoggerMessage(Level = LogLevel.Error, Message = "The database of the accounts did not answer.")]
    public static partial void DatabaseFailed(ILogger logger, Exception exception);
}
