using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Rules;

/// <summary>Creates, changes, turns on and deletes the rules that people write.</summary>
internal sealed class OwnRuleService(VardhallDbContext database, AuditLog audit, RuleDirectory directory, RequestLimits limits, TimeProvider clock)
{
    private static readonly (int, string) _notUsable = (StatusCodes.Status409Conflict, "This version of Vardhall cannot use this rule, so it cannot change it either. It can only delete it.");

    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    /// <returns>Null when it is done, and otherwise why not.</returns>
    public async Task<(int Status, string Reason)?> CreateAsync(ClaimsPrincipal actor, OwnRuleRequest request, CancellationToken cancellationToken)
    {
        // Before the lock, because it can need a connection of its own
        var urgentPercent = (await limits.GetAsync(cancellationToken).ConfigureAwait(false)).UrgentPercent;
        return await ChangeAsync(async () =>
        {
            if (FindProblem(request, urgentPercent) is { } problem)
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
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <returns>Null when it is done, and otherwise why not.</returns>
    public async Task<(int Status, string Reason)?> ChangeAsync(ClaimsPrincipal actor, Guid id, OwnRuleRequest request, CancellationToken cancellationToken)
    {
        var urgentPercent = (await limits.GetAsync(cancellationToken).ConfigureAwait(false)).UrgentPercent;
        return await ChangeAsync(async () =>
        {
            var (rule, refusal) = await FindAsync(actor, id, request.Version, cancellationToken).ConfigureAwait(false);
            if (rule == null)
            {
                return refusal;
            }

            // Without the directory it belongs to people, and stays theirs when the directory is back
            rule.Source = null;
            if (ReadUsable(rule) is not { } old)
            {
                return _notUsable;
            }

            if (FindProblem(request, urgentPercent) is { } problem)
            {
                return problem;
            }

            if (request.Scope.Effect != old.Effect)
            {
                return (StatusCodes.Status400BadRequest, "A rule keeps its effect. Make a new rule for the other one.");
            }

            var before = RuleJson.Describe(rule);
            // Nobody looked at what it sets aside now. One that marks as urgent stays on, because without it something would be set aside
            if (rule.IsOn && (old.Effect == RuleEffect.SetAside) && (RuleJson.Write(old) != RuleJson.Write(request.Scope)))
            {
                rule.Mode = StoredRule.OnlyCounts;
            }

            (rule.Name, rule.Reason, rule.Scope, rule.ChangedBy, rule.ChangedAt) = (request.Name.Trim(), request.Reason.Trim(), RuleJson.Write(request.Scope), actor.Identity!.Name!, clock.GetUtcNow());
            audit.AddChange(actor, "Changed a rule", rule.Name, before, RuleJson.Describe(rule));
            return null;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <returns>Null when it is done, and otherwise why not.</returns>
    public Task<(int Status, string Reason)?> ChangeAsync(ClaimsPrincipal actor, Guid id, OwnRuleChange change, CancellationToken cancellationToken) =>
        ChangeAsync(async () =>
        {
            // Without a mode, nobody knows what was meant
            if ((change.Mode is not { } mode) || !Enum.IsDefined(mode))
            {
                return (StatusCodes.Status400BadRequest, "A rule cannot be set to this.");
            }

            var (rule, refusal) = await FindAsync(actor, id, change.Version, cancellationToken).ConfigureAwait(false);
            if (rule == null)
            {
                return refusal;
            }

            if ((mode == CheckMode.On) && !Access.May(actor, Permissions.RulesActivate))
            {
                return (StatusCodes.Status403Forbidden, "Only an administrator can turn a rule on.");
            }

            if (ReadUsable(rule) is not { } scope)
            {
                return _notUsable;
            }

            if ((mode == CheckMode.On) && RuleMatcher.HasEnded(scope, Today))
            {
                return (StatusCodes.Status400BadRequest, "The last day of this rule is over, so it would do nothing. Change the day first.");
            }

            if (mode == rule.KnownMode)
            {
                return null;
            }

            var before = RuleJson.Describe(rule);
            (rule.Mode, rule.ChangedBy, rule.ChangedAt) = (StoredRule.GetMode(mode), actor.Identity!.Name!, clock.GetUtcNow());
            audit.AddChange(actor, mode switch { CheckMode.On => "Turned on a rule", CheckMode.Count => "Set a rule to only count", _ => "Turned off a rule" }, rule.Name, before, RuleJson.Describe(rule));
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

        // It would be back within a minute
        if (directory.FindFile(rule.Source) is { } file)
        {
            return (null, (StatusCodes.Status409Conflict, $"This rule comes from the file {file}. Change it there."));
        }

        return rule.IsOn && !Access.May(actor, Permissions.RulesActivate)
            ? (null, (StatusCodes.Status403Forbidden, "Only an administrator can change, turn off or delete a rule that is on."))
            : (rule, null);
    }

    private static RuleScope? ReadUsable(StoredRule rule) => rule.KnownMode == null ? null : RuleJson.Read(rule.Scope);

    private (int Status, string Reason)? FindProblem(OwnRuleRequest request, decimal urgentPercent) =>
        RuleChecks.Find(request, Today, urgentPercent) is [var problem, ..] ? (StatusCodes.Status400BadRequest, problem.Reason) : null;
}
