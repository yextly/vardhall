using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.FalseAlarms;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Decisions;

/// <summary>Reads what the plugins said, together with the false alarms, the decisions and the exceptions as they are now. They count at once, although the reading is kept.</summary>
internal sealed partial class DecisionReader(HubReader reader, FalseAlarmReader falseAlarms, ExceptionReader exceptions, SupportReader support, TimeProvider clock, IServiceProvider services, ILogger<DecisionReader> logger)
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
            .Where(x => (x.UndoneAt == null) || x.WasExploited || (x.AttackedAt != null))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        try
        {
            await KeepAttacksAsync(_database, snapshot, decisions, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when ((ex is DbException or InvalidOperationException) && !cancellationToken.IsCancellationRequested)
        {
            // The sources still say it, so the page is right without it. The next reading tries again
            LogNotKept(ex);
        }

        return await CoverAsync(decisions.Count == 0 ? snapshot : snapshot.With(new DecisionSet(decisions, today)), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Remembers what attackers use now, without a page. It asks no plugin while no decision could change.</summary>
    public async Task KeepAttacksAsync(CancellationToken cancellationToken)
    {
        if (_database == null)
        {
            return;
        }

        var today = Today;
        var decisions = await _database.Decisions.AsNoTracking()
            .Where(x => (x.UndoneAt == null) && !x.WasExploited && (x.AttackedAt == null) && ((x.EndsOn == null) || (x.EndsOn >= today)))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (decisions.Count > 0)
        {
            await KeepAttacksAsync(_database, await reader.GetAsync(cancellationToken).ConfigureAwait(false), decisions, cancellationToken).ConfigureAwait(false);
        }
    }

    // The sources can forget it, and then an old decision would count again without anybody deciding
    private async Task KeepAttacksAsync(VardhallDbContext database, Snapshot snapshot, List<Decision> decisions, CancellationToken cancellationToken)
    {
        var candidates = decisions.Where(x => !x.WasExploited && (x.AttackedAt == null) && (DecisionRules.GetState(x, Today) == DecisionState.Active)).ToLookup(x => x.Component, StringComparer.Ordinal);
        if (candidates.Count == 0)
        {
            return;
        }

        var attacked = (snapshot.AllFindings ?? [])
            .Where(x => candidates.Contains(x.Component.Key) && snapshot.IsExploited(x))
            .SelectMany(x => candidates[x.Component.Key].Where(d => snapshot.Covers(d, x)))
            .ToHashSet();
        if (attacked.Count == 0)
        {
            return;
        }

        var (now, ids) = (clock.GetUtcNow(), attacked.Select(x => x.Id).ToList());
        await database.Decisions
            .Where(x => ids.Contains(x.Id) && (x.AttackedAt == null))
            .ExecuteUpdateAsync(x => x.SetProperty(d => d.AttackedAt, now), cancellationToken)
            .ConfigureAwait(false);
        foreach (var decision in attacked)
        {
            decision.AttackedAt = now;
        }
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "The database could not keep that attackers use something that somebody decided about. It is tried again.")]
    private partial void LogNotKept(Exception exception);
}
