using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Expiry;

/// <summary>Turns the expiry on or off, or lets it only count.</summary>
internal sealed class ExpiryService(VardhallDbContext database, AuditLog audit, LinkWorker worker, TimeProvider clock)
{
    /// <returns>Null when it is done, and otherwise why not.</returns>
    public async Task<(int Status, string Reason)?> ChangeAsync(ClaimsPrincipal actor, CheckMode? chosen, CancellationToken cancellationToken)
    {
        // Without a mode, nobody knows what was meant
        if (chosen is not (CheckMode.Off or CheckMode.Count or CheckMode.On))
        {
            return (StatusCodes.Status400BadRequest, "Say whether the expiry is on, off, or only counts.");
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

            if (expiry.Mode == CheckMode.Off)
            {
                // Nobody could see what was announced, so that starts again
                await database.LockPlacesAsync(await database.Places.Select(x => x.Name).ToListAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
                await database.LockBuildsAsync(cancellationToken).ConfigureAwait(false);
                await database.Links.Where(x => x.AnnouncedAt != null).ExecuteUpdateAsync(x => x.SetProperty(l => l.AnnouncedAt, (DateTimeOffset?)null), cancellationToken).ConfigureAwait(false);
                await database.Builds.Where(x => x.AnnouncedAt != null).ExecuteUpdateAsync(x => x.SetProperty(b => b.AnnouncedAt, (DateTimeOffset?)null), cancellationToken).ConfigureAwait(false);
            }

            (expiry.Mode, expiry.ChangedBy, expiry.ChangedAt) = (chosen.Value, actor.Identity!.Name!, clock.GetUtcNow());
            audit.Add(actor, chosen switch { CheckMode.On => "Turned on the expiry", CheckMode.Count => "Set the expiry to only count", _ => "Turned off the expiry" });
            await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            worker.Signal();
            return null;
        }
    }
}
