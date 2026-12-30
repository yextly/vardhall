using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Rules;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Decisions;

/// <summary>Makes and undoes decisions about findings.</summary>
internal sealed class DecisionService(HubReader reader, RequestLimits limits, VardhallDbContext database, AuditLog audit, TimeProvider clock)
{
    /// <returns>Why it was refused, and with which status. Null when it was not.</returns>
    public Task<(int Status, string Reason)?> MakeAsync(ClaimsPrincipal actor, DecisionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return MakeAsync(actor, request, [request.Vulnerability ?? ""], isOne: true, cancellationToken);
    }

    /// <summary>Decides the same about several vulnerabilities of a component. All of them, or none.</summary>
    /// <returns>Why it was refused, and with which status. Null when it was not.</returns>
    public async Task<(int Status, string Reason)?> MakeAsync(ClaimsPrincipal actor, SeveralDecisionsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        List<string> vulnerabilities = [.. (request.Vulnerabilities ?? []).OfType<string>().Distinct(StringComparer.Ordinal)];
        return vulnerabilities.Count is 0 or > SeveralDecisionsRequest.Maximum
            ? (StatusCodes.Status400BadRequest, $"Choose 1 to {SeveralDecisionsRequest.Maximum} vulnerabilities.")
            : await MakeAsync(actor, new DecisionRequest(null, request.Component, request.Kind, request.Scope, request.Build, request.Reason, request.EndsOn), vulnerabilities, isOne: false, cancellationToken).ConfigureAwait(false);
    }

    private async Task<(int Status, string Reason)?> MakeAsync(ClaimsPrincipal actor, DecisionRequest request, IReadOnlyList<string> vulnerabilities, bool isOne, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var reason = request.Reason?.Trim() ?? "";
        if (FindProblem(request, reason, today, (await limits.GetAsync(cancellationToken).ConfigureAwait(false)).AcceptedRiskMonths) is { } problem)
        {
            return (StatusCodes.Status400BadRequest, problem);
        }

        var snapshot = await reader.GetAsync(cancellationToken).ConfigureAwait(false);
        var chosen = vulnerabilities.ToHashSet(StringComparer.Ordinal);
        var all = (snapshot.AllFindings ?? []).Where(x => (x.Component.Key == request.Component) && chosen.Contains(x.Vulnerability.Id)).ToLookup(x => x.Vulnerability.Id, StringComparer.Ordinal);
        // What the sources forgot is not in this reading
        var attacks = isOne ? null : RuleLimits.Create(snapshot.AllFindings ?? [], await DecisionReader.GetAttackedAsync(database, await database.Decisions.AsNoTracking().Where(x => x.WasExploited || (x.AttackedAt != null)).ToListAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false), new HashSet<Guid>(), snapshot.Limits);
        var decisions = new List<(Decision Decision, List<Finding> Findings)>();
        foreach (var vulnerability in vulnerabilities)
        {
            // Which of them it is, when there is more than one
            var name = isOne ? "" : $"{vulnerability}: ";
            var findings = all[vulnerability].ToList();
            if (findings.Count == 0)
            {
                return (StatusCodes.Status404NotFound, $"{(isOne ? "" : "Nothing was decided, because one of them is not there any more. ")}The hub had no such vulnerability when it was read.");
            }

            var isExploited = findings.Exists(snapshot.IsExploited);
            if ((attacks != null) && (isExploited || findings.Exists(attacks.WasAttacked)))
            {
                return (StatusCodes.Status409Conflict, $"{name}Attackers use this vulnerability, or used it before, so it needs a decision of its own. Nothing was decided.");
            }

            if (isExploited && !request.IsExploited)
            {
                return (StatusCodes.Status409Conflict, "Attackers use this vulnerability, and the page did not say it yet. Look at it again, and then decide.");
            }

            HubProject? project = null;
            if (request.Scope != DecisionScope.Everywhere)
            {
                // Only for something that has the finding, so nobody decides about the wrong build by mistake
                project = request.Build is { } build ? snapshot.Find(build) : null;
                if ((project == null) || !findings.Exists(x => (x.Project == project.Uuid) || ((request.Scope == DecisionScope.Product) && (snapshot.Find(x.Project)!.ProductKey == project.ProductKey))))
                {
                    return (StatusCodes.Status400BadRequest, isOne || (request.Build == null) ? "Choose a build that has this vulnerability." : $"{name}{(request.Scope == DecisionScope.Product ? "No build of the chosen product has" : "The chosen build does not have")} this vulnerability. Nothing was decided.");
                }
            }

            decisions.Add((new Decision
            {
                Id = Guid.CreateVersion7(),
                Vulnerability = vulnerability,
                Component = request.Component!,
                Kind = request.Kind,
                Scope = request.Scope,
                Product = project?.Name,
                IsContainer = project?.IsContainer == true,
                IsCluster = project?.IsCluster == true,
                IsVm = project?.IsVm == true,
                Version = request.Scope == DecisionScope.Build ? project!.Version ?? "" : null,
                Reason = reason,
                EndsOn = request.EndsOn,
                WasExploited = isExploited,
                MadeBy = actor.Identity!.Name!,
                MadeAt = now,
            }, findings));
        }

        var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await database.LockDecisionsAsync(cancellationToken).ConfigureAwait(false);
            var others = new DecisionSet(await database.Decisions.AsNoTracking().Where(x => (x.Component == request.Component) && (x.UndoneAt == null)).ToListAsync(cancellationToken).ConfigureAwait(false), today);
            foreach (var (decision, findings) in decisions)
            {
                // Another source can know the problem by a number that the old decision does not include. Then it is still open
                // One from before attackers used it can be decided again
                var project = request.Scope == DecisionScope.Everywhere ? null : snapshot.Find(request.Build!.Value)!;
                var included = findings.Where(x => (project == null) || (request.Scope == DecisionScope.Product ? snapshot.Find(x.Project)!.ProductKey == project.ProductKey : x.Project == project.Uuid));
                if (included.All(f => others.Find(snapshot, f).Any(x => (x.Scope == decision.Scope) && DecisionRules.KnowsAttackers(x, snapshot.IsExploited(f)))))
                {
                    return (StatusCodes.Status409Conflict, isOne ? "There is already a decision for this. Undo it first." : $"{decision.Vulnerability}: There is already a decision for this. Nothing was decided.");
                }

                database.Decisions.Add(decision);
                audit.Add(actor, Describe(decision), Name(findings[0], decision));
            }

            await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
    }

    /// <returns>False when there is no such decision that still counts.</returns>
    public async Task<bool> UndoAsync(ClaimsPrincipal actor, Guid id, CancellationToken cancellationToken)
    {
        var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            // The one who is first undoes it, and the other one gets nothing
            var (name, now) = (actor.Identity!.Name!, clock.GetUtcNow());
            var count = await database.Decisions
                .Where(x => (x.Id == id) && (x.UndoneAt == null))
                .ExecuteUpdateAsync(x => x.SetProperty(d => d.UndoneBy, name).SetProperty(d => d.UndoneAt, now), cancellationToken)
                .ConfigureAwait(false);
            if (count == 0)
            {
                return false;
            }

            var decision = await database.Decisions.AsNoTracking().SingleAsync(x => x.Id == id, cancellationToken).ConfigureAwait(false);
            audit.Add(actor, "Undid a decision", $"{decision.Vulnerability} in {decision.Component}, {DescribeScope(decision)}");
            await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
    }

    private static string? FindProblem(DecisionRequest request, string reason, DateOnly today, int months) =>
        !Enum.IsDefined(request.Kind) || !Enum.IsDefined(request.Scope) ? "Choose what you decide, and for what it counts."
        : reason.Length is 0 or > Decision.MaximumReason ? $"The reason needs 1 to {Decision.MaximumReason} characters."
        // PostgreSQL does not take every character
        : reason.Any(x => char.IsControl(x) && x is not ('\n' or '\r' or '\t')) ? "The reason has a character that cannot be kept."
        : request.EndsOn < today ? "The last day is in the past."
        : (request.Kind == DecisionKind.RiskAccepted) && (request.EndsOn is not { } end || (end > today.AddMonths(months))) ? $"An accepted risk needs a last day, at most {Text.Months(months)} from now."
        : null;

    private static string Name(Finding finding, Decision decision) => $"{decision.Vulnerability} in {$"{finding.Component.Name} {finding.Component.Version}".TrimEnd()}, {DescribeScope(decision)}";

    private static string Describe(Decision decision)
    {
        var kind = decision.Kind == DecisionKind.RiskAccepted ? $"Accepted the risk of a vulnerability{(decision.WasExploited ? " that attackers use" : "")}" : "Decided that a vulnerability does not affect";
        return decision.EndsOn is { } end ? $"{kind}, until {end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}" : kind;
    }

    private static string DescribeScope(Decision decision) => decision.Scope switch
    {
        DecisionScope.Everywhere => "everywhere",
        DecisionScope.Product => $"all builds of {decision.Product}",
        _ => $"only {decision.Product} {decision.Version}".TrimEnd(),
    };
}
