namespace Yextly.Vardhall.Hub;

/// <summary>The host cannot start with these options. The message is shown to the user as it is.</summary>
internal sealed class WebHostException(string message, Exception? innerException = null) : Exception(message, innerException);
