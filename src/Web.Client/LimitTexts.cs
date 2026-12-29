using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Web.Client;

/// <summary>The limits of this instance, for the texts of the pages. They are asked for once in each visit.</summary>
public sealed class LimitTexts(HttpClient client)
{
    private Task? _reading;
    private IReadOnlyList<LimitInfo> _limits = [];

    /// <summary>Whether the host was asked, also when it did not say them.</summary>
    public bool IsAnswered { get; private set; }

    /// <summary>Other values than before can be known now.</summary>
    public event Action? Changed;

    public bool IsKnown => _limits.Count > 0;

    /// <summary>Without an answer, the next call asks again.</summary>
    public Task LoadAsync() => IsKnown || (_reading is { IsCompleted: false }) ? _reading ?? Task.CompletedTask : _reading = ReadAsync();

    /// <summary>After a change. The old values stay when there is no answer.</summary>
    public Task ReloadAsync() => _reading = ReadAsync();

    /// <returns>Such as "30 days". Never the default when the value is not known, because a page would then say something wrong.</returns>
    public string Days(string name) => Find(name) is { } limit ? Text.Limit(limit, limit.Value) : "some days (the limit could not be read)";

    /// <returns>Such as "10 %", or what to say while it is not known.</returns>
    public string Percent(string name) => Find(name) is { } limit ? $"{Text.LimitValue(limit.Value)} %" : "an unknown % (the limit could not be read)";

    /// <returns>Such as "At most 3 months from now.", or nothing while it is not known. The host checks it in any case.</returns>
    public string AtMost(string name) => GetValue(name) is { } months ? $"At most {Text.Months((int)months)} from now." : "";

    /// <summary>The latest day for a form.</summary>
    /// <returns>Null when the limit is not known.</returns>
    public DateOnly? GetLatest(string name, DateOnly today) => GetValue(name) is { } months ? today.AddMonths((int)months) : null;

    /// <returns>Null when it is not known.</returns>
    public decimal? GetValue(string name) => Find(name)?.Value;

    private LimitInfo? Find(string name) => _limits.FirstOrDefault(x => x.Name == name);

    private async Task ReadAsync()
    {
        // An own reader, because the time of this answer is not the time of the page
        var (answer, _) = await new HubApi(client).GetAsync<LimitList>("limits", CancellationToken.None).ConfigureAwait(true);
        if (answer != null)
        {
            _limits = answer.Content.Limits;
        }

        IsAnswered = true;
        Changed?.Invoke();
    }
}
