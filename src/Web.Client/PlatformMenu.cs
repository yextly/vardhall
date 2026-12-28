using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Web.Client;

/// <summary>The platforms with a plugin, for the menu. They are asked for once, because a plugin is added or removed only with a restart of the hub.</summary>
public sealed class PlatformMenu(HttpClient client)
{
    private Task? _reading;
    private bool _isKnown;

    /// <summary>Whether nothing is missing.</summary>
    public bool IsKnown => _isKnown;

    public IReadOnlyList<PlatformLink> Platforms { get; private set; } = [];

    /// <summary>Why an entry can be missing.</summary>
    public IReadOnlyList<string> Problems { get; private set; } = [];

    /// <summary>Without an answer, or while a plugin is missing in it, some entries are missing, and the next call asks again.</summary>
    public Task LoadAsync() => _isKnown || (_reading is { IsCompleted: false }) ? _reading ?? Task.CompletedTask : _reading = ReadAsync();

    private async Task ReadAsync()
    {
        // An own reader, because the time of this answer is not the time of the page
        var (answer, _) = await new HubApi(client).GetAsync<IReadOnlyList<PlatformLink>>("platforms", CancellationToken.None).ConfigureAwait(true);
        (_isKnown, Platforms, Problems) = (answer is { Problems.Count: 0 }, answer?.Content ?? Platforms, answer?.Problems ?? Problems);
    }
}
