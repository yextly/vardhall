namespace Yextly.Vardhall.Hub.Reading;

/// <summary>A plugin did not give a complete answer. The message is for the reader of a page, so it has no address and no key in it.</summary>
internal sealed class PluginFailureException(string message, bool canPassByItself = false) : Exception(message)
{
    /// <summary>The same request can work a moment later.</summary>
    public bool CanPassByItself => canPassByItself;
}
