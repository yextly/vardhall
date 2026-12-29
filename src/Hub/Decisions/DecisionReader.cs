using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.FalseAlarms;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Rules;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Decisions;

/// <summary>Reads what the plugins said, together with the false alarms, the decisions and the exceptions as they are now. They count at once, although the reading is kept.</summary>
internal sealed partial class DecisionReader(HubReader reader, FalseAlarmReader falseAlarms, ExceptionReader exceptions, SupportReader support, RuleCache cache, RuleDirectory directory, RequestLimits limits, TimeProvider clock, IServiceProvider services, ILogger<DecisionReader> logger)
{
    // Without a sign-in there is no database, and nobody who could decide
    private readonly VardhallDbContext? _database = services.GetService<VardhallDbContext>();

    public DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public async Task<Snapshot> GetAsync(CancellationToken cancellationToken)
    {
        var (snapshot, _) = await ReadAsync(withAllRules: false, cancellationToken).ConfigureAwait(false);
        return AddNotices(snapshot);
    }

    private Snapshot AddNotices(Snapshot snapshot)
    {
        snapshot = AddHeldBack(snapshot);
        // What a file does not set aside any more can still be set aside
        if (directory.FindFailure(clock.GetUtcNow()) is { } reason)
        {
            snapshot = snapshot.With([new("The rules could not be read from their files. Those of the last time still count.", reason)]);
        }

        return snapshot;
    }

    private static Snapshot AddHeldBack(Snapshot snapshot) =>
        // Only now it is known whether they are open, because a decision or an exception can hold them too
        snapshot.GetFindings(FindingGroup.Open).Any(snapshot.IsHeldBack)
            ? snapshot.With([new($"The false alarms are in the lists, because the answer of a plugin that can know vulnerabilities is missing or older than {Text.Count(snapshot.Limits.RuleSourceAge.Days, "day")}. It could say that attackers use them.")])
            : snapshot;

    // The rules of the same moment, because a page would show a rule as on that the reading does not know yet
    private async Task<(Snapshot Snapshot, IReadOnlyList<StoredRule> Rules)> ReadAsync(bool withAllRules, CancellationToken cancellationToken)
    {
        var snapshot = await falseAlarms.ApplyAsync(await reader.GetAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        if (_database == null)
        {
            return (snapshot, []);
        }

        var today = Today;
        var decisions = await _database.Decisions.AsNoTracking()
            .Where(x => (x.UndoneAt == null) || x.WasExploited || (x.AttackedAt != null))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        // Before writing, so a failure does not lose what is known
        var attacked = await GetAttackedAsync(_database, decisions, cancellationToken).ConfigureAwait(false);
        try
        {
            await KeepAttacksAsync(_database, snapshot, decisions, attacked, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when ((ex is DbException or InvalidOperationException) && !cancellationToken.IsCancellationRequested)
        {
            // The sources still say it, so the page is right without it. The next reading tries again
            LogNotKept(ex);
        }

        snapshot = await CoverAsync(decisions.Count == 0 ? snapshot : snapshot.With(new DecisionSet(decisions, today)), cancellationToken).ConfigureAwait(false);
        var mode = await GetModeAsync(cancellationToken).ConfigureAwait(false);
        var rules = await _database.OwnRules.AsNoTracking().Where(x => withAllRules || ((x.Mode != StoredRule.OnlyCounts) && (x.Mode != StoredRule.Off))).OrderBy(x => x.Name).ThenBy(x => x.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var own = rules.Where(x => x.IsOn).Select(x => (Rule: x, Scope: x.KnownMode == null ? null : RuleJson.Read(x.Scope))).ToList();
        if ((mode == CheckMode.Off) && (attacked.Count == 0) && (own.Count == 0))
        {
            cache.Clear();
            return (snapshot, rules);
        }

        // It could say that something is urgent, so no other one sets anything aside
        var foreign = own.Where(x => x.Scope == null).Select(x => $"\"{x.Rule.Name}\"").ToList();
        var (quiet, set) = cache.Get(snapshot.WithoutDecisions, mode, [.. own.Where(x => (x.Scope != null) && !RuleMatcher.HasEnded(x.Scope, today)).Select(x => (x.Rule, x.Scope!))], attacked, today, foreign.Count > 0);
        List<Problem> problems = [];
        if (foreign.Count > 0)
        {
            problems.Add(new($"This version of Vardhall cannot use every rule that is on: {string.Join(", ", foreign)}. No rule sets anything aside until Vardhall is updated, an administrator deletes {(foreign.Count == 1 ? "it" : "them")}, or the file that {(foreign.Count == 1 ? "it comes" : "they come")} from is changed."));
        }
        // Otherwise there would be more open ones from one day to the next, and nobody would know why. When a source never answered, the pages say that already
        else if (((mode == CheckMode.On) || set.CanSetAside) && snapshot.IsComplete && !snapshot.IsEnoughForRules)
        {
            problems.Add(new($"No rule sets anything aside now, because a source cannot be used and its last answer is older than {Text.Count(snapshot.Limits.RuleSourceAge.Days, "day")}."));
        }

        return (snapshot.With(quiet, set, problems), rules);
    }

    /// <summary>The same, with what the page of the rules needs to count.</summary>
    public async Task<RuleReading> GetForRulesAsync(CancellationToken cancellationToken)
    {
        var (snapshot, rules) = await ReadAsync(withAllRules: true, cancellationToken).ConfigureAwait(false);
        snapshot = AddNotices(snapshot);
        if (_database == null)
        {
            return new RuleReading(snapshot, RuleLimits.Create([], new HashSet<string>(), new HashSet<Guid>(), snapshot.Limits), [], Today);
        }

        var decisions = await _database.Decisions.AsNoTracking().Where(x => x.WasExploited || (x.AttackedAt != null)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var attacked = await GetAttackedAsync(_database, decisions, cancellationToken).ConfigureAwait(false);
        return new RuleReading(snapshot, RuleLimits.Create(snapshot.AllFindings ?? [], attacked, snapshot.GetBuildsForRules(), snapshot.Limits), rules, Today);
    }

    /// <summary>Remembers what attackers use now, without a page. It asks no plugin while no decision could change and no rule looks at it.</summary>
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
        if ((decisions.Count > 0) || (await GetModeAsync(cancellationToken).ConfigureAwait(false) != CheckMode.Off)
            || await _database.OwnRules.AnyAsync(x => x.Mode != StoredRule.Off, cancellationToken).ConfigureAwait(false))
        {
            var attacked = await GetAttackedAsync(_database, decisions, cancellationToken).ConfigureAwait(false);
            await KeepAttacksAsync(_database, await reader.GetAsync(cancellationToken).ConfigureAwait(false), decisions, attacked, cancellationToken).ConfigureAwait(false);
        }
    }

    // The sources can forget it, and then an old decision would count again without anybody deciding
    private async Task KeepAttacksAsync(VardhallDbContext database, Snapshot snapshot, List<Decision> decisions, IReadOnlySet<string> known, CancellationToken cancellationToken)
    {
        await KeepInDecisionsAsync(database, snapshot, decisions, cancellationToken).ConfigureAwait(false);

        // In the same order for everybody, so two readers never wait for each other
        List<string> found = [.. (snapshot.AllFindings ?? [])
            .Where(snapshot.IsExploited)
            .Select(x => x.Vulnerability.Id)
            .Where(x => !known.Contains(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal)];
        // The database cannot keep a strange number, and it must not stop the others
        string[] numbers = [.. found.Where(x => (x.Length <= Attack.MaximumNumber) && !x.Any(c => char.IsControl(c) || char.IsSurrogate(c)))];
        if (numbers.Length < found.Count)
        {
            LogLeftOut(found.Count - numbers.Length);
        }

        if (numbers.Length > 0)
        {
            await database.KeepAttacksAsync(numbers, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task KeepInDecisionsAsync(VardhallDbContext database, Snapshot snapshot, List<Decision> decisions, CancellationToken cancellationToken)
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

    /// <summary>The numbers of all that attackers used once.</summary>
    /// <param name="database">Where it is kept.</param>
    /// <param name="decisions">With those that know of attackers, because one can be from before the table.</param>
    /// <param name="cancellationToken">To stop.</param>
    public static async Task<IReadOnlySet<string>> GetAttackedAsync(VardhallDbContext database, List<Decision> decisions, CancellationToken cancellationToken) =>
        (await database.Attacks.AsNoTracking().Select(x => x.Number).ToListAsync(cancellationToken).ConfigureAwait(false))
            .Concat(decisions.Where(x => x.WasExploited || (x.AttackedAt != null)).Select(x => x.Vulnerability))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private async Task<CheckMode> GetModeAsync(CancellationToken cancellationToken) =>
        (await GetRulesAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(x => x.Kind == RuleKind.LowRisk)?.Mode ?? CheckMode.Off;

    /// <summary>What somebody chose for the rules. One that is missing is off.</summary>
    public async Task<IReadOnlyList<Rule>> GetRulesAsync(CancellationToken cancellationToken) =>
        _database == null ? [] : await _database.Rules.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);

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

        var report = await support.GetAsync(snapshot.WithoutDecisions, await limits.GetAsync(cancellationToken).ConfigureAwait(false), SupportReader.ShortWait, cancellationToken).ConfigureAwait(false);
        var isMissing = (snapshot.AllFindings ?? []).Select(x => x.Project).Distinct().Any(x => !report.Builds.ContainsKey(x) && snapshot.Find(x) is { } project && (project.IsActive || snapshot.IsInUse(project)));
        return snapshot.With(CoverSet.Create(snapshot, report, active), isMissing ? [new("It is not known yet which products are in some of the builds, so the exceptions do not cover their vulnerabilities. Until then they are in the lists.")] : []);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} vulnerabilities that attackers use have a number that cannot be kept, because it is too long or has strange characters. A rule can set them aside when the source does not say it any more.")]
    private partial void LogLeftOut(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The database could not keep that attackers use something. It is tried again.")]
    private partial void LogNotKept(Exception exception);
}
