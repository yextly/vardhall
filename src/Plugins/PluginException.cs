using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Plugins;

/// <summary>The plugin cannot do what was asked. Vardhall shows the message to people, so it has no address and no key in it.</summary>
public sealed class PluginException : Exception
{
    /// <param name="message">For people.</param>
    /// <param name="innerException">The whole reason. It goes to the log of the plugin only.</param>
    /// <param name="canPassByItself">The same request can work a moment later.</param>
    public PluginException(string message, Exception? innerException = null, bool canPassByItself = false)
        : base(message, innerException)
    {
        CanPassByItself = canPassByItself;
    }

    public bool CanPassByItself { get; }

    /// <summary>Why the source could not be read. Null when it is not about the source.</summary>
    public SourceFailure? Failure { get; init; }
}
