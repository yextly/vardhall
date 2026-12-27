using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.SignIn;

/// <summary>Deletes what is too old, and blocks accounts that nobody uses.</summary>
internal sealed partial class Maintenance(IServiceScopeFactory scopes, SignInSettings settings, TimeProvider clock, ILogger<Maintenance> logger) : BackgroundService
{
    public static readonly TimeSpan UnusedLimit = TimeSpan.FromDays(90);

    private static readonly TimeSpan _interval = TimeSpan.FromHours(1);

    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var database = scope.ServiceProvider.GetRequiredService<VardhallDbContext>();
            var now = clock.GetUtcNow();

            await database.Sessions.Where(x => x.ExpiresAt <= now).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await database.PersonalLinks.Where(x => x.ExpiresAt <= now).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            var oldest = now.AddDays(-settings.AuditDays);
            await database.AuditEntries.Where(x => x.Time < oldest).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

            await BlockUnusedAsync(database, scope.ServiceProvider.GetRequiredService<AuditLog>(), now - UnusedLimit, cancellationToken).ConfigureAwait(false);

            // Last, because the accounts matter more
            var unused = now - DatabaseAnswerStore.UnusedLimit;
            await database.PluginAnswers.Where(x => x.ValidUntil < unused).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval);
        do
        {
            try
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when ((ex is DbException or DbUpdateException or InvalidOperationException) && !stoppingToken.IsCancellationRequested)
            {
                // The next run does what this one did not
                LogFailure(ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    private static async Task BlockUnusedAsync(VardhallDbContext database, AuditLog audit, DateTimeOffset limit, CancellationToken cancellationToken)
    {
        var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await database.LockAccountsAsync(cancellationToken).ConfigureAwait(false);
            var active = await database.Users.Where(x => !x.IsBlocked).ToListAsync(cancellationToken).ConfigureAwait(false);

            // Somebody has to be able to unblock the others
            var kept = active.Where(x => x.Role == Role.Administrator).MaxBy(x => (x.LastSignIn != null, x.LastActivity));
            foreach (var account in active.Where(x => (x != kept) && (x.LastActivity < limit)))
            {
                account.IsBlocked = true;
                audit.Add(AuditLog.System, "Blocked an account that was not used for 90 days", account.UserName);
                await database.Sessions.Where(x => x.AccountId == account.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            }

            await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The hourly clean-up of accounts, sessions, audit entries and kept answers did not finish. It is tried again in an hour.")]
    private partial void LogFailure(Exception exception);
}
