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
    /// <returns>False when there is no such rule or mode.</returns>
    public async Task<bool> ChangeAsync(ClaimsPrincipal actor, RuleKind kind, CheckMode mode, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(kind) || !Enum.IsDefined(mode))
        {
            return false;
        }

        var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await database.LockDecisionsAsync(cancellationToken).ConfigureAwait(false);
            var rule = await database.Rules.SingleOrDefaultAsync(x => x.Kind == kind, cancellationToken).ConfigureAwait(false);
            if (mode == (rule?.Mode ?? CheckMode.Off))
            {
                return true;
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
            return true;
        }
    }
}
