using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Reading;

/// <summary>A plugin did not give a complete answer. The message is for the reader of a page, so it has no address and no key in it.</summary>
internal sealed class PluginFailureException(string message, bool canPassByItself = false) : Exception(message)
{
    /// <summary>The same request can work a moment later.</summary>
    public bool CanPassByItself => canPassByItself;

    /// <summary>Why the plugin could not read its source. Null when it did not say it.</summary>
    public PluginFailure? Cause { get; init; }
}
