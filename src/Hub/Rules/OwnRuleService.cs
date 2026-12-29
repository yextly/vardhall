using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Rules;

/// <summary>Creates, changes and deletes the rules that people write. In this version they only count.</summary>
internal sealed class OwnRuleService(VardhallDbContext database, AuditLog audit, TimeProvider clock)
{
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    /// <returns>Null when it is done, and otherwise why not.</returns>
    public Task<(int Status, string Reason)?> CreateAsync(ClaimsPrincipal actor, OwnRuleRequest request, CancellationToken cancellationToken) =>
        ChangeAsync(async () =>
        {
            if (FindProblem(request) is { } problem)
            {
                return problem;
            }

            if (await database.OwnRules.CountAsync(cancellationToken).ConfigureAwait(false) >= RuleChecks.MaximumRules)
            {
                return (StatusCodes.Status400BadRequest, $"There are {RuleChecks.MaximumRules} rules already. Delete one first.");
            }

            var rule = new StoredRule
            {
                Id = Guid.CreateVersion7(),
                Name = request.Name.Trim(),
                Reason = request.Reason.Trim(),
                Mode = StoredRule.OnlyCounts,
                Scope = RuleJson.Write(request.Scope),
                ChangedBy = actor.Identity!.Name!,
                ChangedAt = clock.GetUtcNow(),
            };
            database.OwnRules.Add(rule);
            audit.AddChange(actor, "Created a rule", rule.Name, null, RuleJson.Describe(rule));
            return null;
        }, cancellationToken);

    /// <returns>Null when it is done, and otherwise why not.</returns>
    public Task<(int Status, string Reason)?> ChangeAsync(ClaimsPrincipal actor, Guid id, OwnRuleRequest request, CancellationToken cancellationToken) =>
        ChangeAsync(async () =>
        {
            var (rule, refusal) = await FindAsync(actor, id, request.Version, cancellationToken).ConfigureAwait(false);
            if (rule == null)
            {
                return refusal;
            }

            if (rule.IsOn || (RuleJson.Read(rule.Scope) is not { } old))
            {
                return (StatusCodes.Status409Conflict, "This version of Vardhall cannot use this rule, so it cannot change it either. It can only delete it.");
            }

            if (FindProblem(request) is { } problem)
            {
                return problem;
            }

            if (request.Scope.Effect != old.Effect)
            {
                return (StatusCodes.Status400BadRequest, "A rule keeps its effect. Make a new rule for the other one.");
            }

            var before = RuleJson.Describe(rule);
            (rule.Name, rule.Reason, rule.Scope, rule.ChangedBy, rule.ChangedAt) = (request.Name.Trim(), request.Reason.Trim(), RuleJson.Write(request.Scope), actor.Identity!.Name!, clock.GetUtcNow());
            audit.AddChange(actor, "Changed a rule", rule.Name, before, RuleJson.Describe(rule));
            return null;
        }, cancellationToken);

    /// <summary>Works for a rule that cannot be used too.</summary>
    /// <returns>Null when it is done, and otherwise why not.</returns>
    public Task<(int Status, string Reason)?> DeleteAsync(ClaimsPrincipal actor, Guid id, uint? version, CancellationToken cancellationToken) =>
        ChangeAsync(async () =>
        {
            var (rule, refusal) = await FindAsync(actor, id, version, cancellationToken).ConfigureAwait(false);
            if (rule == null)
            {
                return refusal;
            }

            database.OwnRules.Remove(rule);
            audit.AddChange(actor, "Deleted a rule", rule.Name, RuleJson.Describe(rule), null);
            return null;
        }, cancellationToken);

    // One at a time, and the log is in the same transaction. So a change without an entry is not made
    private async Task<(int Status, string Reason)?> ChangeAsync(Func<Task<(int Status, string Reason)?>> change, CancellationToken cancellationToken)
    {
        var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await database.LockDecisionsAsync(cancellationToken).ConfigureAwait(false);
            if (await change().ConfigureAwait(false) is { } refusal)
            {
                return refusal;
            }

            await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
    }

    private async Task<(StoredRule? Rule, (int Status, string Reason)? Refusal)> FindAsync(ClaimsPrincipal actor, Guid id, uint? version, CancellationToken cancellationToken)
    {
        if (await database.OwnRules.SingleOrDefaultAsync(x => x.Id == id, cancellationToken).ConfigureAwait(false) is not { } rule)
        {
            return (null, (StatusCodes.Status404NotFound, "There is no such rule. Somebody can have deleted it."));
        }

        if (rule.Version != version)
        {
            return (null, (StatusCodes.Status409Conflict, "Somebody else changed this rule. Look at it as it is now, and try again."));
        }

        return rule.IsOn && !actor.IsInRole(nameof(Role.Administrator))
            ? (null, (StatusCodes.Status403Forbidden, "Only an administrator can change or delete a rule that is on."))
            : (rule, null);
    }

    private (int Status, string Reason)? FindProblem(OwnRuleRequest request) =>
        RuleChecks.Find(request, Today) is [var problem, ..] ? (StatusCodes.Status400BadRequest, problem.Reason) : null;
}
