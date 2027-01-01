using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Web.Client;

namespace Yextly.Vardhall.Hub.Storage;

internal sealed class VardhallDbContext(DbContextOptions<VardhallDbContext> options) : IdentityUserContext<Account, Guid>(options)
{
    // Any number, as long as nothing else in the database uses it
    private const long AccountsLock = 7_305_811;
    internal const long TablesLock = 7_305_812;
    private const int NamesLock = 7_305_813;
    private const long DecisionsLock = 7_305_815;
    private const long LimitsLock = 7_305_816;
    private const long ContainerApplicationsLock = 7_305_817;
    private const int PlacesLock = 7_305_818;
    private const int VmsLock = 7_305_819;

    private static readonly TimeSpan _longestUpdate = TimeSpan.FromMinutes(10);

    public DbSet<Session> Sessions => Set<Session>();

    public DbSet<PersonalLink> PersonalLinks => Set<PersonalLink>();

    public DbSet<ApiKey> Keys => Set<ApiKey>();

    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    public DbSet<Installation> Installations => Set<Installation>();

    public DbSet<PluginAnswer> PluginAnswers => Set<PluginAnswer>();

    public DbSet<Decision> Decisions => Set<Decision>();

    public DbSet<SupportException> SupportExceptions => Set<SupportException>();

    public DbSet<Rule> Rules => Set<Rule>();

    public DbSet<StoredRule> OwnRules => Set<StoredRule>();

    public DbSet<StoredLimit> Limits => Set<StoredLimit>();

    public DbSet<Attack> Attacks => Set<Attack>();

    public DbSet<RunningContainer> RunningContainers => Set<RunningContainer>();

    public DbSet<ContainerApplication> ContainerApplications => Set<ContainerApplication>();

    public DbSet<EnvironmentFile> EnvironmentFiles => Set<EnvironmentFile>();

    public DbSet<StoredPlace> Places => Set<StoredPlace>();

    public DbSet<StoredLink> Links => Set<StoredLink>();

    public DbSet<StoredBuild> Builds => Set<StoredBuild>();

    public DbSet<StoredVm> Vms => Set<StoredVm>();

    /// <summary>Always one row.</summary>
    public DbSet<StoredExpiry> Expiry => Set<StoredExpiry>();

    /// <summary>Whether a newer version changed the tables, in a way that this one does not know.</summary>
    public async Task<bool> IsNewerAsync(CancellationToken cancellationToken) =>
        (await Database.GetAppliedMigrationsAsync(cancellationToken).ConfigureAwait(false)).Except(Database.GetMigrations(), StringComparer.Ordinal).Any();

    /// <summary>Brings the tables up to date, one set-up at a time. The lock of the framework ends after each step, so two of them could do the next one twice.</summary>
    /// <returns>False when a newer version changed them. Then nothing is done.</returns>
    public async Task<bool> UpdateTablesAsync(CancellationToken cancellationToken)
    {
        // Another set-up can take long, and so can a change of a large table
        Database.SetCommandTimeout(_longestUpdate);
        var creator = this.GetService<IRelationalDatabaseCreator>();
        if (!await creator.ExistsAsync(cancellationToken).ConfigureAwait(false))
        {
            await creator.CreateAsync(cancellationToken).ConfigureAwait(false);
        }

        // The lock belongs to the connection, so that has to stay open
        await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Database.ExecuteSqlAsync($"SELECT pg_advisory_lock({TablesLock})", cancellationToken).ConfigureAwait(false);
            try
            {
                if (await IsNewerAsync(cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }

                await Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
                return true;
            }
            finally
            {
                await Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock({TablesLock})", CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            await Database.CloseConnectionAsync().ConfigureAwait(false);
            Database.SetCommandTimeout((int?)null);
        }
    }

    /// <summary>Lets one transaction at a time change who is an administrator. Two of them could otherwise remove the last two.</summary>
    public Task LockAccountsAsync(CancellationToken cancellationToken) =>
        Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({AccountsLock})", cancellationToken);

    /// <summary>Lets one transaction at a time do what is done once for the whole installation.</summary>
    public Task LockInstallationAsync(CancellationToken cancellationToken) =>
        Database.ExecuteSqlAsync($"SELECT 1 FROM installation FOR UPDATE", cancellationToken);

    /// <summary>Lets one transaction at a time change these environments or clusters, also when they are not there yet. The others do not wait.</summary>
    /// <param name="names">In any order.</param>
    /// <param name="cancellationToken">Stops the waiting.</param>
    public async Task LockPlacesAsync(IReadOnlyList<string> names, CancellationToken cancellationToken)
    {
        // By their numbers, because two names can have the same one
        foreach (var number in names.Select(GetNumber).Distinct().Order())
        {
            await Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({PlacesLock}, {number})", cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Lets one upload at a time replace the SBOM of a VM. It takes long, so this belongs to the connection and not to a transaction.</summary>
    /// <returns>Whether nobody else has it. Nothing waits.</returns>
    public async Task<bool> TryLockVmAsync(string name, CancellationToken cancellationToken)
    {
        await Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        // Without the token, because after a cancellation the connection could go back to the pool with the lock
        return (await Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock({VmsLock}, {GetNumber(name)})").ToListAsync(CancellationToken.None).ConfigureAwait(false))[0];
    }

    public Task UnlockVmAsync(string name) =>
        Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock({VmsLock}, {GetNumber(name)})", CancellationToken.None);

    /// <summary>Adds or replaces what is known about the last SBOM of a VM.</summary>
    public Task<int> KeepVmAsync(StoredVm vm, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(vm);

        return Database.ExecuteSqlAsync(
            $"""
            INSERT INTO vms ("Name", "SbomCreatedAt", "Components", "UsualComponents", "ShortUploads")
            VALUES ({vm.Name}, {vm.SbomCreatedAt.ToUniversalTime()}, {vm.Components}, {vm.UsualComponents}, {vm.ShortUploads})
            ON CONFLICT ("Name") DO UPDATE SET "SbomCreatedAt" = EXCLUDED."SbomCreatedAt", "Components" = EXCLUDED."Components", "UsualComponents" = EXCLUDED."UsualComponents", "ShortUploads" = EXCLUDED."ShortUploads"
            """,
            cancellationToken);
    }

    /// <summary>Lets one transaction at a time change what is inside of the containers.</summary>
    public Task LockContainerApplicationsAsync(CancellationToken cancellationToken) =>
        Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({ContainerApplicationsLock})", cancellationToken);

    /// <summary>Lets one transaction at a time add a decision or an exception, or add or change a rule. Two of them could otherwise add the same twice.</summary>
    public Task LockDecisionsAsync(CancellationToken cancellationToken) =>
        Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({DecisionsLock})", cancellationToken);

    /// <summary>Lets one transaction at a time change the limits. Two of them could otherwise both think that they are the first.</summary>
    public Task LockLimitsAsync(CancellationToken cancellationToken) =>
        Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LimitsLock})", cancellationToken);

    /// <summary>Lets one transaction at a time change what the expiry does.</summary>
    public Task LockExpiryAsync(CancellationToken cancellationToken) =>
        Database.ExecuteSqlAsync($"SELECT 1 FROM expiry FOR UPDATE", cancellationToken);

    /// <summary>Gives builds a time. Two calls at the same moment do not disturb each other.</summary>
    /// <param name="builds">Each one once.</param>
    /// <param name="isRenewed">Whether a time that is there starts again. It never becomes shorter.</param>
    /// <param name="cancellationToken">Stops it.</param>
    public Task KeepBuildsAsync(IReadOnlyCollection<StoredBuild> builds, bool isRenewed, CancellationToken cancellationToken)
    {
        var sorted = Sort(builds);
        if (sorted.Count == 0)
        {
            return Task.CompletedTask;
        }

        var (kinds, keys, versions, names) = (sorted.Select(x => x.Kind.ToString()).ToArray(), sorted.Select(x => x.Key).ToArray(), sorted.Select(x => x.Version).ToArray(), sorted.Select(x => x.Name).ToArray());
        var (endsAt, renewedAt, renewedBy) = (sorted[0].EndsAt, sorted[0].RenewedAt, sorted[0].RenewedBy);
        return isRenewed
            ? Database.ExecuteSqlAsync(
                $"""
                INSERT INTO builds ("Kind", "Key", "Version", "Name", "EndsAt", "RenewedAt", "RenewedBy")
                SELECT kind, key, version, name, {endsAt}, {renewedAt}, {renewedBy} FROM unnest({kinds}, {keys}, {versions}, {names}) AS new (kind, key, version, name)
                ON CONFLICT ("Kind", "Key", "Version") DO UPDATE SET "EndsAt" = GREATEST(builds."EndsAt", EXCLUDED."EndsAt"), "RenewedAt" = EXCLUDED."RenewedAt", "RenewedBy" = EXCLUDED."RenewedBy", "AnnouncedAt" = NULL
                """,
                cancellationToken)
            : Database.ExecuteSqlAsync(
                $"""
                INSERT INTO builds ("Kind", "Key", "Version", "Name", "EndsAt", "RenewedAt", "RenewedBy")
                SELECT kind, key, version, name, {endsAt}, {renewedAt}, {renewedBy} FROM unnest({kinds}, {keys}, {versions}, {names}) AS new (kind, key, version, name)
                ON CONFLICT DO NOTHING
                """,
                cancellationToken);
    }

    /// <summary>Lets one transaction at a time change the builds. For one that changes many of them.</summary>
    public Task LockBuildsAsync(CancellationToken cancellationToken) =>
        Database.ExecuteSqlAsync($"LOCK TABLE builds IN SHARE ROW EXCLUSIVE MODE", cancellationToken);

    /// <summary>Says since when the pages announce the end of builds. One that somebody renewed meanwhile stays as it is.</summary>
    /// <param name="builds">Each one once, as it was read.</param>
    /// <param name="at">Null when they do not end soon any more.</param>
    /// <param name="cancellationToken">Stops it.</param>
    public async Task AnnounceBuildsAsync(IReadOnlyCollection<StoredBuild> builds, DateTimeOffset? at, CancellationToken cancellationToken)
    {
        if (builds.Count == 0)
        {
            return;
        }

        await LockBuildsAsync(cancellationToken).ConfigureAwait(false);
        var (kinds, keys, versions, ends, renewals) = Split(builds);
        await Database.ExecuteSqlAsync(
            $"""
            UPDATE builds SET "AnnouncedAt" = {at} FROM unnest({kinds}, {keys}, {versions}, {ends}, {renewals}) AS old (kind, key, version, ends, renewed)
            WHERE "Kind" = kind AND "Key" = key AND "Version" = version AND "EndsAt" = ends AND "RenewedAt" = renewed
            """,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Takes builds away. One that somebody renewed meanwhile stays.</summary>
    /// <param name="builds">Each one once, as it was read.</param>
    /// <param name="cancellationToken">Stops it.</param>
    public async Task ForgetBuildsAsync(IReadOnlyCollection<StoredBuild> builds, CancellationToken cancellationToken)
    {
        if (builds.Count == 0)
        {
            return;
        }

        await LockBuildsAsync(cancellationToken).ConfigureAwait(false);
        var (kinds, keys, versions, ends, renewals) = Split(builds);
        await Database.ExecuteSqlAsync(
            $"""
            DELETE FROM builds USING unnest({kinds}, {keys}, {versions}, {ends}, {renewals}) AS old (kind, key, version, ends, renewed)
            WHERE "Kind" = kind AND "Key" = key AND "Version" = version AND "EndsAt" = ends AND "RenewedAt" = renewed
            """,
            cancellationToken).ConfigureAwait(false);
    }

    private static (string[] Kinds, string[] Keys, string[] Versions, DateTimeOffset[] Ends, DateTimeOffset[] Renewals) Split(IReadOnlyCollection<StoredBuild> builds) =>
        ([.. builds.Select(x => x.Kind.ToString())], [.. builds.Select(x => x.Key)], [.. builds.Select(x => x.Version)], [.. builds.Select(x => x.EndsAt)], [.. builds.Select(x => x.RenewedAt)]);

    /// <summary>Ends builds at once, whatever their time says. One that is retired already stays as it is, unless only the tag of an earlier version did it.</summary>
    /// <param name="builds">Each one once, with the same time and key.</param>
    /// <param name="at">The current time.</param>
    /// <param name="announcedAt">Null when it ends at once.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>How many it changed.</returns>
    public Task<int> RetireBuildsAsync(IReadOnlyCollection<StoredBuild> builds, DateTimeOffset at, DateTimeOffset? announcedAt, CancellationToken cancellationToken)
    {
        var sorted = Sort(builds);
        if (sorted.Count == 0)
        {
            return Task.FromResult(0);
        }

        var (kinds, keys, versions, names) = (sorted.Select(x => x.Kind.ToString()).ToArray(), sorted.Select(x => x.Key).ToArray(), sorted.Select(x => x.Version).ToArray(), sorted.Select(x => x.Name).ToArray());
        var (lines, imports) = (sorted.Select(x => x.RetiredLines).ToArray(), sorted.Select(x => x.RetiredImport).ToArray());
        var (now, endsAt, who) = (at.ToUniversalTime(), sorted[0].EndsAt, sorted[0].RenewedBy);
        var announced = announcedAt?.ToUniversalTime();
        return Database.ExecuteSqlAsync(
            $"""
            INSERT INTO builds ("Kind", "Key", "Version", "Name", "EndsAt", "RenewedAt", "RenewedBy", "AnnouncedAt", "RetiredAt", "RetiredBy", "RetiredLines", "RetiredImport")
            SELECT kind, key, version, name, {endsAt}, {now}, {who}, {announced}, {now}, {who}, lines, imported FROM unnest({kinds}, {keys}, {versions}, {names}, {lines}, {imports}) AS new (kind, key, version, name, lines, imported)
            ON CONFLICT ("Kind", "Key", "Version") DO UPDATE SET "EndsAt" = EXCLUDED."EndsAt", "AnnouncedAt" = EXCLUDED."AnnouncedAt", "RetiredAt" = EXCLUDED."RetiredAt", "RetiredBy" = EXCLUDED."RetiredBy", "RetiredLines" = EXCLUDED."RetiredLines", "RetiredImport" = EXCLUDED."RetiredImport" WHERE builds."RetiredAt" IS NULL OR (builds."RetiredBy" = {AuditLog.System} AND EXCLUDED."RetiredBy" <> {AuditLog.System})
            """,
            cancellationToken);
    }

    /// <summary>Lets retired builds count again, because they run somewhere. A retirement at the same moment waits, or is seen here.</summary>
    /// <param name="targets">A cluster has no version, and then it is all of its SBOMs.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>Those that were retired.</returns>
    public async Task<IReadOnlyList<LinkTarget>> TakeBackBuildsAsync(IReadOnlyCollection<LinkTarget> targets, CancellationToken cancellationToken)
    {
        await LockBuildsAsync(cancellationToken).ConfigureAwait(false);
        var keys = targets.Select(x => x.Key.Key.Name).Distinct(StringComparer.Ordinal).ToList();
        var rows = await Builds.Where(x => (x.RetiredAt != null) && keys.Contains(x.Key)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var back = new List<LinkTarget>();
        foreach (var row in rows)
        {
            var build = new LinkTarget(row.Kind, row.Name, row.Version);
            if (targets.Any(x => x.IsFor(build)))
            {
                (row.RetiredAt, row.RetiredBy, row.RetiredLines, row.RetiredImport, row.AnnouncedAt) = (null, null, null, null, null);
                back.Add(build);
            }
        }

        return back;
    }

    /// <summary>Two readers can do it at the same time.</summary>
    public Task KeepAttacksAsync(string[] numbers, DateTimeOffset now, CancellationToken cancellationToken) =>
        Database.ExecuteSqlAsync($"""INSERT INTO attacks ("Number", "SeenAt") SELECT number, {now} FROM unnest({numbers}) AS number ON CONFLICT DO NOTHING""", cancellationToken);

    // Always in the same order, so two calls never wait for each other
    private static List<StoredBuild> Sort(IReadOnlyCollection<StoredBuild> builds) =>
        [.. builds.OrderBy(x => x.Kind).ThenBy(x => x.Key, StringComparer.Ordinal).ThenBy(x => x.Version, StringComparer.Ordinal)];

    /// <summary>Lets one transaction at a time try a password. Many at once could otherwise all count as the first wrong one.</summary>
    /// <remarks>The name is locked too, because attempts would answer faster for a name that has no account.</remarks>
    public async Task LockAccountAsync(string normalizedName, CancellationToken cancellationToken)
    {
        // Two names can have the same number. Then they only wait for each other
        var number = GetNumber(normalizedName);
        await Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({NamesLock}, {number})", cancellationToken).ConfigureAwait(false);
        await Database.ExecuteSqlAsync($"""SELECT 1 FROM accounts WHERE "NormalizedUserName" = {normalizedName} FOR UPDATE""", cancellationToken).ConfigureAwait(false);
    }

    private static int GetNumber(string name) => BinaryPrimitives.ReadInt32BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(name)));

    protected override void OnModelCreating(ModelBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        base.OnModelCreating(builder);

        builder.Entity<Account>(x =>
        {
            x.ToTable("accounts");
            x.Property(a => a.Role).HasConversion<string>().HasMaxLength(20);
        });
        builder.Entity<IdentityUserLogin<Guid>>().ToTable("account_links");
        builder.Entity<IdentityUserToken<Guid>>().ToTable("account_tokens");
        builder.Entity<IdentityUserClaim<Guid>>().ToTable("account_claims");

        builder.Entity<Session>(x =>
        {
            x.ToTable("sessions");
            x.HasKey(s => s.TokenHash);
            x.HasOne(s => s.Account).WithMany().HasForeignKey(s => s.AccountId).OnDelete(DeleteBehavior.Cascade);
            x.Property(s => s.Provider).HasMaxLength(50);
            x.Property(s => s.NewAuthenticatorKey).HasMaxLength(100);
        });
        builder.Entity<PersonalLink>(x =>
        {
            x.ToTable("personal_links");
            x.HasIndex(l => l.TokenHash).IsUnique();
            x.HasOne(l => l.Account).WithMany().HasForeignKey(l => l.AccountId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<ApiKey>(x =>
        {
            x.ToTable("keys");
            x.HasIndex(k => k.TokenHash).IsUnique();
            x.Property(k => k.Name).HasMaxLength(100);
            x.Property(k => k.Purpose).HasConversion<string>().HasMaxLength(20);
        });
        builder.Entity<AuditEntry>(x =>
        {
            x.ToTable("audit_entries");
            x.HasIndex(a => a.Time);
            x.Property(a => a.Actor).HasMaxLength(300);
            x.Property(a => a.Action).HasMaxLength(100);
            x.Property(a => a.Subject).HasMaxLength(AuditEntry.MaximumSubject);
            x.Property(a => a.Provider).HasMaxLength(50);
            x.Property(a => a.Address).HasMaxLength(60);
        });
        builder.Entity<Installation>(x =>
        {
            x.ToTable("installation");
            x.Property(i => i.Id).ValueGeneratedNever();
        });
        builder.Entity<PluginAnswer>(x =>
        {
            x.ToTable("plugin_answers");
            x.HasKey(a => new { a.Source, a.Plugin, a.Question });
            x.Property(a => a.Source).HasMaxLength(64);
            x.Property(a => a.Plugin).HasMaxLength(100);
            x.Property(a => a.Question).HasMaxLength(200);
        });
        builder.Entity<Decision>(x =>
        {
            x.ToTable("decisions");
            x.Property(d => d.Id).ValueGeneratedNever();
            x.Property(d => d.Kind).HasConversion<string>().HasMaxLength(20);
            x.Property(d => d.Scope).HasConversion<string>().HasMaxLength(20);
            x.Property(d => d.Reason).HasMaxLength(Decision.MaximumReason);
            x.Property(d => d.MadeBy).HasMaxLength(300);
            x.Property(d => d.UndoneBy).HasMaxLength(300);
        });
        builder.Entity<SupportException>(x =>
        {
            x.ToTable("support_exceptions");
            x.Property(e => e.Id).ValueGeneratedNever();
            x.Property(e => e.Cause).HasConversion<string>().HasMaxLength(20);
            x.Property(e => e.Reference).HasMaxLength(SupportException.MaximumName);
            x.Property(e => e.Responsible).HasMaxLength(SupportException.MaximumName);
            x.Property(e => e.Measures).HasMaxLength(SupportException.MaximumText);
            x.Property(e => e.Note).HasMaxLength(SupportException.MaximumText);
            x.Property(e => e.MadeBy).HasMaxLength(300);
            x.Property(e => e.EndedBy).HasMaxLength(300);
        });
        builder.Entity<Rule>(x =>
        {
            x.ToTable("rules");
            x.HasKey(r => r.Kind);
            x.Property(r => r.Kind).HasConversion<string>().HasMaxLength(50);
            x.Property(r => r.Mode).HasConversion<string>().HasMaxLength(20);
            x.Property(r => r.ChangedBy).HasMaxLength(300);
        });
        builder.Entity<StoredRule>(x =>
        {
            x.ToTable("own_rules");
            x.Property(r => r.Id).ValueGeneratedNever();
            x.Property(r => r.Name).HasMaxLength(RuleChecks.MaximumName);
            x.Property(r => r.Reason).HasMaxLength(RuleChecks.MaximumReason);
            x.Property(r => r.Mode).HasMaxLength(20);
            x.Property(r => r.Scope).HasColumnType("jsonb");
            x.Property(r => r.Source).HasMaxLength(300);
            x.Property(r => r.ChangedBy).HasMaxLength(300);
            x.Property(r => r.Version).IsRowVersion();
            x.Ignore(r => r.IsOn);
        });
        builder.Entity<StoredLimit>(x =>
        {
            x.ToTable("limits");
            x.HasKey(l => l.Name);
            x.Property(l => l.Name).HasMaxLength(50);
            x.Property(l => l.Value).HasPrecision(9, 2);
            x.Property(l => l.ChangedBy).HasMaxLength(300);
        });
        builder.Entity<Attack>(x =>
        {
            x.ToTable("attacks");
            x.HasKey(a => a.Number);
        });
        builder.Entity<RunningContainer>(x =>
        {
            x.ToTable("running_containers");
            x.Property(c => c.Id).ValueGeneratedNever();
        });
        builder.Entity<ContainerApplication>(x =>
        {
            x.ToTable("container_applications");
            x.Property(a => a.Id).ValueGeneratedNever();
        });
        builder.Entity<EnvironmentFile>(x =>
        {
            x.ToTable("environment_files");
            x.HasKey(f => f.Environment);
        });
        builder.Entity<StoredPlace>(x =>
        {
            x.ToTable("places");
            x.Property(p => p.Id).ValueGeneratedNever();
            x.Property(p => p.Kind).HasConversion<string>().HasMaxLength(20);
            x.HasIndex(p => p.Name).IsUnique();
            x.HasMany(p => p.Links).WithOne().HasForeignKey(l => l.PlaceId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<StoredLink>(x =>
        {
            x.ToTable("links");
            x.Property(l => l.Id).ValueGeneratedNever();
            x.Property(l => l.Kind).HasConversion<string>().HasMaxLength(20);
            x.Property(l => l.RenewedBy).HasMaxLength(300);
        });
        builder.Entity<StoredBuild>(x =>
        {
            x.ToTable("builds");
            x.HasKey(b => new { b.Kind, b.Key, b.Version });
            x.Property(b => b.Kind).HasConversion<string>().HasMaxLength(20);
            x.Property(b => b.RenewedBy).HasMaxLength(300);
            x.Property(b => b.RetiredBy).HasMaxLength(300);
        });
        builder.Entity<StoredVm>(x =>
        {
            x.ToTable("vms");
            x.HasKey(v => v.Name);
        });
        builder.Entity<StoredExpiry>(x =>
        {
            x.ToTable("expiry");
            x.Property(e => e.Id).ValueGeneratedNever();
            x.Property(e => e.Mode).HasConversion<string>().HasMaxLength(20);
            x.Property(e => e.ChangedBy).HasMaxLength(300);
        });
    }
}
