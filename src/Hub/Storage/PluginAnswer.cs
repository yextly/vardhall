namespace Yextly.Vardhall.Hub.Storage;

/// <summary>The last complete answer of a plugin to one question. It can be deleted at any time, because the plugin can be asked again.</summary>
internal sealed class PluginAnswer
{
    /// <summary>A hash of the address of the container, so another one with the same plugin gets its own answers.</summary>
    public required string Source { get; init; }

    public required string Plugin { get; init; }

    public required string Question { get; init; }

    /// <summary>How the content is written. Another version of Vardhall does not guess what it means.</summary>
    public required int Format { get; init; }

    public required DateTimeOffset ConfirmedAt { get; init; }

    /// <summary>Until then the plugin is not asked.</summary>
    public required DateTimeOffset ValidUntil { get; init; }

    public required byte[] Content { get; init; }
}
