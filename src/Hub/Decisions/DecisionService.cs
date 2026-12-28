using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Decisions;

/// <summary>Makes and undoes decisions about findings.</summary>
internal sealed class DecisionService(HubReader reader, VardhallDbContext database, AuditLog audit, TimeProvider clock)
{
    /// <returns>Why it was refused, and with which status. Null when it was not.</returns>
    public async Task<(int Status, string Reason)?> MakeAsync(ClaimsPrincipal actor, DecisionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var reason = request.Reason?.Trim() ?? "";
        if (FindProblem(request, reason, today) is { } problem)
        {
            return (StatusCodes.Status400BadRequest, problem);
        }

        var snapshot = await reader.GetAsync(cancellationToken).ConfigureAwait(false);
        var key = new FindingKey(request.Vulnerability ?? "", request.Component ?? "");
        var findings = (snapshot.AllFindings ?? []).Where(x => FindingKey.Create(x) == key).ToList();
        if (findings.Count == 0)
        {
            return (StatusCodes.Status404NotFound, "The hub had no such vulnerability when it was read.");
        }

        var isExploited = findings.Exists(snapshot.IsExploited);
        if (isExploited && !request.IsExploited)
        {
            return (StatusCodes.Status409Conflict, "Attackers use this vulnerability, and the page did not say it yet. Look at it again, and then decide.");
        }

        HubProject? project = null;
        if (request.Scope != DecisionScope.Everywhere)
        {
            // Only for something that has the finding, so nobody decides about the wrong build by mistake
            if (request.Build is not { } build || !findings.Exists(x => x.Project == build))
            {
                return (StatusCodes.Status400BadRequest, "Choose a build that has this vulnerability.");
            }

            project = snapshot.Find(build)!;
        }

        var decision = new Decision
        {
            Id = Guid.CreateVersion7(),
            Vulnerability = key.Vulnerability,
            Component = key.Component,
            Kind = request.Kind,
            Scope = request.Scope,
            Product = project?.Name,
            IsContainer = project?.IsContainer == true,
            IsCluster = project?.IsCluster == true,
            Version = request.Scope == DecisionScope.Build ? project!.Version ?? "" : null,
            Reason = reason,
            EndsOn = request.EndsOn,
            WasExploited = isExploited,
            MadeBy = actor.Identity!.Name!,
            MadeAt = now,
        };

        var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await database.LockDecisionsAsync(cancellationToken).ConfigureAwait(false);
            var others = new DecisionSet(await database.Decisions.AsNoTracking().Where(x => (x.Component == decision.Component) && (x.UndoneAt == null)).ToListAsync(cancellationToken).ConfigureAwait(false), today);
            // Another source can know the problem by a number that the old decision does not include. Then it is still open
            // One from before attackers used it can be decided again
            var included = findings.Where(x => (project == null) || (request.Scope == DecisionScope.Product ? snapshot.Find(x.Project)!.ProductKey == project.ProductKey : x.Project == project.Uuid));
            if (included.All(f => others.Find(snapshot, f).Any(x => (x.Scope == decision.Scope) && DecisionRules.KnowsAttackers(x, snapshot.IsExploited(f)))))
            {
                return (StatusCodes.Status409Conflict, "There is already a decision for this. Undo it first.");
            }

            database.Decisions.Add(decision);
            audit.Add(actor, Describe(decision), Name(findings[0], decision));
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

    private static string? FindProblem(DecisionRequest request, string reason, DateOnly today) =>
        !Enum.IsDefined(request.Kind) || !Enum.IsDefined(request.Scope) ? "Choose what you decide, and for what it counts."
        : reason.Length is 0 or > Decision.MaximumReason ? $"The reason needs 1 to {Decision.MaximumReason} characters."
        // PostgreSQL does not take every character
        : reason.Any(x => char.IsControl(x) && x is not ('\n' or '\r' or '\t')) ? "The reason has a character that cannot be kept."
        : request.EndsOn < today ? "The last day is in the past."
        : (request.Kind == DecisionKind.RiskAccepted) && (request.EndsOn is not { } end || (end > today.AddYears(1))) ? "An accepted risk needs a last day, at most a year from now."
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
