using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Expiry;

/// <summary>Turns the expiry off, or lets it count.</summary>
internal sealed class ExpiryService(VardhallDbContext database, AuditLog audit, TimeProvider clock)
{
    /// <returns>Null when it is done, and otherwise why not.</returns>
    public async Task<(int Status, string Reason)?> ChangeAsync(ClaimsPrincipal actor, CheckMode? chosen, CancellationToken cancellationToken)
    {
        // Without a mode, nobody knows what was meant
        if (chosen is not (CheckMode.Off or CheckMode.Count))
        {
            return (StatusCodes.Status400BadRequest, "In this version, the expiry can be off or only count.");
        }

        var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await database.LockExpiryAsync(cancellationToken).ConfigureAwait(false);
            var expiry = await database.Expiry.SingleAsync(cancellationToken).ConfigureAwait(false);
            if (expiry.Mode == chosen)
            {
                return null;
            }

            (expiry.Mode, expiry.ChangedBy, expiry.ChangedAt) = (chosen.Value, actor.Identity!.Name!, clock.GetUtcNow());
            audit.Add(actor, chosen == CheckMode.Count ? "Set the expiry to only count" : "Turned off the expiry");
            await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            return null;
        }
    }
}
