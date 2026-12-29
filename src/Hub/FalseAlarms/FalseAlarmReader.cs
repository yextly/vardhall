using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.FalseAlarms;

/// <summary>Compares each reading once with what the makers fixed. No page waits long for it, because until then everything is only open.</summary>
internal sealed class FalseAlarmReader(FalseAlarmSettings settings, TimeProvider clock)
{
    /// <summary>The first download takes a minute. A page shows what is there after this time.</summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(1);

    private readonly Lock _lock = new();
    private volatile FixesReading? _last;
    private (Snapshot Snapshot, FixesReading Fixes, Lazy<FalseAlarmSet> Set)? _current;

    public FalseAlarmSettings Settings => settings;

    private bool IsOff => settings.Modes.Values.All(x => x == CheckMode.Off);

    /// <summary>The same reading, where the false alarms are not open any more.</summary>
    public async Task<Snapshot> ApplyAsync(Snapshot snapshot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (IsOff || (await FindFixesAsync(snapshot, cancellationToken).ConfigureAwait(false) is not { } fixes))
        {
            return IsOff ? snapshot : snapshot.With(FalseAlarmSet.Empty, [new("False alarms are not recognized yet, because the data of the makers are still being read. Until then they are in the lists.")]);
        }

        if (fixes.Catalog.IsEmpty)
        {
            return fixes.Problems.Count == 0 ? snapshot : snapshot.With(FalseAlarmSet.Empty, fixes.Problems);
        }

        Lazy<FalseAlarmSet> set;
        lock (_lock)
        {
            if ((_current is not { } current) || (current.Snapshot != snapshot) || (current.Fixes != fixes))
            {
                _current = current = (snapshot, fixes, new Lazy<FalseAlarmSet>(() => FalseAlarmSet.Create(snapshot.AllFindings ?? [], fixes.Catalog, settings, snapshot.MissesFindings)));
            }

            set = current.Set;
        }

        return snapshot.With(set.Value, fixes.Problems);
    }

    // The last answer is good until the next one is there, but not for longer than any other. Nobody may have opened a page for days
    private async Task<FixesReading?> FindFixesAsync(Snapshot snapshot, CancellationToken cancellationToken)
    {
        if (clock.GetUtcNow() - _last?.ConfirmedAt > FixesAge.Maximum)
        {
            _last = null;
        }

        if (!snapshot.Fixes.IsCompleted && (_last == null))
        {
            await Task.WhenAny(snapshot.Fixes, Task.Delay(LongestWait, cancellationToken)).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }

        if (snapshot.Fixes.IsCompletedSuccessfully)
        {
            _last = await snapshot.Fixes.ConfigureAwait(false);
        }

        return _last;
    }
}
