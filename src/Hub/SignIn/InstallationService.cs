using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.SignIn;

/// <summary>Prepares the database, and creates the first administrator once.</summary>
internal sealed class InstallationService(VardhallDbContext database, AccountService accounts, AuditLog audit, TimeProvider clock)
{
    public const string FirstAdministrator = "admin";

    private const string NewerDatabase = "A newer version of Vardhall changed the database. Start that version again, or restore the backup from before the update.";

    /// <returns>False when the database was set up before. Then only its tables were brought up to date.</returns>
    public async Task<bool> SetUpAsync(string passwordFile, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(passwordFile);

        if (!await database.UpdateTablesAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new WebHostException(NewerDatabase);
        }

        var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await database.LockAccountsAsync(cancellationToken).ConfigureAwait(false);
            if (await database.Installations.AnyAsync(cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            var password = SecretToken.Create();
            var now = clock.GetUtcNow();
            var account = new Account { Id = Guid.CreateVersion7(), UserName = FirstAdministrator, Role = Role.Administrator, HasGeneratedPassword = true, LastActivity = now };
            if (await accounts.AddAsync(account, password).ConfigureAwait(false) is { } problem)
            {
                throw new WebHostException($"The first administrator was not created. {problem}");
            }

            database.Installations.Add(new Installation { CompletedAt = now });
            audit.Add(AuditLog.System, "Set up the database, with the first administrator", FirstAdministrator);
            await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            // Before the end of the transaction. If this stops in between, the next run replaces a password that never worked
            await WriteAsync(passwordFile, password, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
    }

    /// <summary>Says why the host cannot start with this database. Null when it can.</summary>
    public async Task<string?> CheckAsync(CancellationToken cancellationToken) =>
        await database.IsNewerAsync(cancellationToken).ConfigureAwait(false) ? NewerDatabase
            : (await database.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false)).Any() || !await database.Installations.AnyAsync(cancellationToken).ConfigureAwait(false)
            ? "The database is not set up for this version. Run the command \"setup\" first."
            : null;

    private static async Task WriteAsync(string fileName, string password, CancellationToken cancellationToken)
    {
        // The rights are given only to a new file
        File.Delete(fileName);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        var writer = new StreamWriter(fileName, options);
        await using (writer.ConfigureAwait(false))
        {
            await writer.WriteLineAsync(password.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
    }
}
