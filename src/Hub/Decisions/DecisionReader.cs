using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.FalseAlarms;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Storage;

namespace Yextly.Vardhall.Hub.Decisions;

/// <summary>Reads what the plugins said, together with the false alarms, the decisions and the exceptions as they are now. They count at once, although the reading is kept.</summary>
internal sealed class DecisionReader(HubReader reader, FalseAlarmReader falseAlarms, ExceptionReader exceptions, SupportReader support, TimeProvider clock, IServiceProvider services)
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
        return await CoverAsync(decisions.Count == 0 ? snapshot : snapshot.With(decisions), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>All about one version of a component, the ended and undone ones included. The newest first.</summary>
    public async Task<IReadOnlyList<Decision>> GetHistoryAsync(string component, CancellationToken cancellationToken) =>
        _database == null ? [] : await _database.Decisions.AsNoTracking().Where(x => x.Component == component).OrderByDescending(x => x.MadeAt).ToListAsync(cancellationToken).ConfigureAwait(false);

    private async Task<Snapshot> CoverAsync(Snapshot snapshot, CancellationToken cancellationToken)
    {
        var active = await exceptions.GetActiveAsync(cancellationToken).ConfigureAwait(false);
        if (active.Count == 0)
        {
            return snapshot;
        }

        var report = await support.GetAsync(snapshot.WithoutDecisions, SupportReader.ShortWait, cancellationToken).ConfigureAwait(false);
        var isMissing = (snapshot.AllFindings ?? []).Select(x => x.Project).Distinct().Any(x => !report.Builds.ContainsKey(x) && snapshot.Find(x) is { } project && (project.IsActive || snapshot.IsInUse(project)));
        return snapshot.With(CoverSet.Create(snapshot, report, active), isMissing ? [new("It is not known yet which products are in some of the builds, so the exceptions do not cover their vulnerabilities. Until then they are in the lists.")] : []);
    }
}
