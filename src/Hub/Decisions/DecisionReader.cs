using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.FalseAlarms;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Storage;

namespace Yextly.Vardhall.Hub.Decisions;

/// <summary>Reads what the plugins said, together with the false alarms and the decisions as they are now. A decision counts at once, although the reading is kept.</summary>
internal sealed class DecisionReader(HubReader reader, FalseAlarmReader falseAlarms, TimeProvider clock, IServiceProvider services)
{
    // Without a sign-in there is no database, and nobody who could decide
    private readonly VardhallDbContext? _database = services.GetService<VardhallDbContext>();

    public DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public async Task<Snapshot> GetAsync(CancellationToken cancellationToken)
    {
        var snapshot = await falseAlarms.ApplyAsync(await reader.GetAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        if (_database == null)
        {
            return snapshot;
        }

        var today = Today;
        var decisions = await _database.Decisions.AsNoTracking()
            .Where(x => (x.UndoneAt == null) && ((x.EndsOn == null) || (x.EndsOn >= today)))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return decisions.Count == 0 ? snapshot : snapshot.With(decisions);
    }

    /// <summary>All about one version of a component, the ended and undone ones included. The newest first.</summary>
    public async Task<IReadOnlyList<Decision>> GetHistoryAsync(string component, CancellationToken cancellationToken) =>
        _database == null ? [] : await _database.Decisions.AsNoTracking().Where(x => x.Component == component).OrderByDescending(x => x.MadeAt).ToListAsync(cancellationToken).ConfigureAwait(false);
}
