using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Rules;

/// <summary>Turns rules on and off.</summary>
internal sealed class RuleService(VardhallDbContext database, AuditLog audit, TimeProvider clock)
{
    /// <returns>Null when it is done, and otherwise why not.</returns>
    public async Task<(int Status, string Reason)?> ChangeAsync(ClaimsPrincipal actor, RuleKind kind, CheckMode? chosen, CancellationToken cancellationToken)
    {
        // Without a mode, nobody knows what was meant
        if (!Enum.IsDefined(kind) || (chosen is not { } mode) || !Enum.IsDefined(mode))
        {
            return (StatusCodes.Status400BadRequest, "There is no such rule, or it cannot be set to this.");
        }

        var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await database.LockDecisionsAsync(cancellationToken).ConfigureAwait(false);
            var rule = await database.Rules.SingleOrDefaultAsync(x => x.Kind == kind, cancellationToken).ConfigureAwait(false);
            var current = rule?.Mode ?? CheckMode.Off;
            // Somebody else can have turned it on since the page was read
            if (((mode == CheckMode.On) || (current == CheckMode.On)) && !Access.May(actor, Permissions.RulesActivate))
            {
                return (StatusCodes.Status403Forbidden, "Only an administrator can turn a rule on, or change one that is on.");
            }

            if (mode == current)
            {
                return null;
            }

            var (name, now) = (actor.Identity!.Name!, clock.GetUtcNow());
            if (rule == null)
            {
                database.Rules.Add(new Rule { Kind = kind, Mode = mode, ChangedBy = name, ChangedAt = now });
            }
            else
            {
                (rule.Mode, rule.ChangedBy, rule.ChangedAt) = (mode, name, now);
            }

            audit.Add(actor, mode switch { CheckMode.On => "Turned on a rule", CheckMode.Count => "Set a rule to only count", _ => "Turned off a rule" }, Text.Rule(kind));
            await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
    }
}
