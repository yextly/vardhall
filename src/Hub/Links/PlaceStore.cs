using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Collector;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Storage;

namespace Yextly.Vardhall.Hub.Links;

/// <summary>Keeps what runs in each environment and cluster. Nothing else knows it.</summary>
internal interface IPlaceStore
{
    /// <returns>Null until what an earlier version wrote was taken over.</returns>
    Task<IReadOnlyList<Place>?> GetAsync(CancellationToken cancellationToken);

    /// <summary>Fails when <see cref="TakeOverAsync"/> would. It changes nothing.</summary>
    Task CheckTakeOverAsync(bool hasBuilds, CancellationToken cancellationToken);

    /// <summary>Does nothing when it was done before.</summary>
    /// <param name="places">What an earlier version wrote.</param>
    /// <param name="hasBuilds">Whether Dependency-Track has any. It can also show none by mistake, and this is done only once.</param>
    /// <param name="cancellationToken">Stops it before anything changed.</param>
    /// <exception cref="PluginFailureException">There is no build, but an earlier version knew environments.</exception>
    Task TakeOverAsync(IReadOnlyList<Place> places, bool hasBuilds, CancellationToken cancellationToken);

    /// <summary>Changes one place. Only a call for the same place, or for its cluster, waits meanwhile.</summary>
    /// <param name="kind">Whether it is an environment or a cluster.</param>
    /// <param name="name">Its name in small letters.</param>
    /// <param name="cluster">The cluster that the change names, in small letters.</param>
    /// <param name="change">Gets the place as it is now, or null when it is not known. What it throws leaves everything as it was.</param>
    /// <param name="running">What the call says that runs there. When it was retired, that is taken back.</param>
    /// <param name="who">The key, for the audit log. The entry is saved together with the change.</param>
    /// <param name="cancellationToken">Stops it before anything changed.</param>
    /// <exception cref="UnknownOutcomeException">It may have been saved.</exception>
    Task<PlaceChange> ChangeAsync(ItemKind kind, string name, string? cluster, Func<Place?, PlaceChange> change, IReadOnlyCollection<LinkTarget> running, string who, CancellationToken cancellationToken);
}

/// <summary>The database went away while it saved, so nobody knows whether it did.</summary>
internal sealed class UnknownOutcomeException(Exception cause) : Exception("The database of Vardhall stopped answering at the very end.", cause);

/// <summary>The pages show an environment and a cluster by their name only, so no name can be both.</summary>
internal static class PlaceNames
{
    /// <param name="known">The places with one of the names.</param>
    /// <param name="linkedClusters">The names of the clusters that some environment is on.</param>
    /// <param name="kind">What the call says about the name.</param>
    /// <param name="name">The place that is changed.</param>
    /// <param name="cluster">The cluster that it is on.</param>
    public static void Check(IReadOnlyList<Place> known, IReadOnlySet<string> linkedClusters, ItemKind kind, string name, string? cluster)
    {
        ArgumentNullException.ThrowIfNull(known);
        ArgumentNullException.ThrowIfNull(linkedClusters);

        if (known.FirstOrDefault(x => (x.Name == name) && x.IsKindKnown && (x.Kind != kind)) is { } other)
        {
            throw new CollectionException($"{other.Path} is there already, so {ItemPath.Create(kind, name)} cannot be. An environment and a cluster cannot have the same name.");
        }

        if (((kind == ItemKind.Environment) && linkedClusters.Contains(name)) || (name == cluster))
        {
            throw new CollectionException($"{ItemPath.Create(ItemKind.Cluster, name)} is a cluster, so there cannot be an environment with the same name.");
        }

        if (known.FirstOrDefault(x => (x.Name == cluster) && x.IsKindKnown && (x.Kind == ItemKind.Environment)) is { } environment)
        {
            throw new CollectionException($"{environment.Path} is an environment, so there cannot be a cluster with the same name.");
        }
    }

    /// <summary>The same for a VM, which has no place of its own. What is there already can go on, or an old device would stop its reports.</summary>
    /// <param name="snapshot">The builds and places as they are now.</param>
    /// <param name="kind">What the call says about the name.</param>
    /// <param name="name">The name in small letters.</param>
    public static void Check(Snapshot snapshot, ItemKind kind, string name)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        List<(ItemKind Kind, string Name)> places = [.. snapshot.Usage.Places.Select(x => (x.Kind, x.Name))
            .Concat(snapshot.Usage.Places.SelectMany(x => x.Links).Where(x => x.Target.Kind == ItemKind.Cluster).Select(x => (x.Target.Kind, x.Target.Name)))
            .Concat(snapshot.Projects.Where(x => x.IsCluster).Select(x => (x.Kind, x.Name)))
            .Where(x => EnvironmentTags.Normalize(x.Name) == name)];
        List<HubProject> vms = [.. snapshot.Projects.Where(x => x.IsVm && (EnvironmentTags.Normalize(x.Name) == name))];
        var isThere = kind == ItemKind.Vm ? vms.Exists(x => x.Version == null) : places.Count > 0;
        if (!isThere && (kind == ItemKind.Vm ? places : [.. vms.Select(x => (x.Kind, x.Name))]).FirstOrDefault() is { Name: not null } other)
        {
            throw new CollectionException($"{ItemPath.Create(other.Kind, other.Name)} is there already, so {ItemPath.Create(kind, name)} cannot be. An environment, a cluster and a VM cannot have the same name.");
        }
    }
}

/// <summary>For a test installation, which has no database.</summary>
internal sealed class MemoryPlaceStore : IPlaceStore
{
    private readonly Lock _lock = new();
    private IReadOnlyList<Place>? _places;

    /// <summary>Takes back what was retired, and returns it.</summary>
    public Func<IReadOnlyCollection<LinkTarget>, IReadOnlyList<LinkTarget>> TakeBack { get; set; } = _ => [];

    public Task<IReadOnlyList<Place>?> GetAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return Task.FromResult(_places);
        }
    }

    public Task CheckTakeOverAsync(bool hasBuilds, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task TakeOverAsync(IReadOnlyList<Place> places, bool hasBuilds, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            _places ??= places;
        }

        return Task.CompletedTask;
    }

    /// <param name="change">Gets the name of the place, and what runs there.</param>
    public void ChangeLinks(Func<string, PlaceLink, PlaceLink> change)
    {
        ArgumentNullException.ThrowIfNull(change);

        lock (_lock)
        {
            _places = _places?.Select(p => p with { Links = [.. p.Links.Select(x => change(p.Name, x))] }).ToList();
        }
    }

    public void Remove(IReadOnlyCollection<string> names)
    {
        lock (_lock)
        {
            _places = _places?.Where(x => !names.Contains(x.Name)).ToList();
        }
    }

    public Task<PlaceChange> ChangeAsync(ItemKind kind, string name, string? cluster, Func<Place?, PlaceChange> change, IReadOnlyCollection<LinkTarget> running, string who, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);

        lock (_lock)
        {
            var places = _places ?? [];
            PlaceNames.Check(places, places.SelectMany(x => x.Links).Where(x => x.Target.Kind == ItemKind.Cluster).Select(x => EnvironmentTags.Normalize(x.Target.Name)).ToHashSet(StringComparer.Ordinal), kind, name, cluster);
            var result = change(places.FirstOrDefault(x => x.Name == name));
            _places = [.. places.Where(x => x.Name != name), .. result.Place is { } place ? new[] { place } : []];
            return Task.FromResult(result with { Back = TakeBack(running) });
        }
    }
}

internal sealed class DatabasePlaceStore(IServiceScopeFactory scopes, TimeProvider clock) : IPlaceStore
{
    public async Task<IReadOnlyList<Place>?> GetAsync(CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var database = scope.ServiceProvider.GetRequiredService<VardhallDbContext>();
            if (!await database.Installations.AnyAsync(x => x.LinksTakenOverAt != null, cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            var places = await database.Places.AsNoTracking().Include(x => x.Links).ToListAsync(cancellationToken).ConfigureAwait(false);
            return [.. places.Select(Read)];
        }
    }

    public async Task CheckTakeOverAsync(bool hasBuilds, CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var database = scope.ServiceProvider.GetRequiredService<VardhallDbContext>();
            if (!await database.Installations.AnyAsync(x => x.LinksTakenOverAt != null, cancellationToken).ConfigureAwait(false))
            {
                await CheckAsync(database, hasBuilds, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public async Task TakeOverAsync(IReadOnlyList<Place> places, bool hasBuilds, CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var database = scope.ServiceProvider.GetRequiredService<VardhallDbContext>();
            var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                // Two calls can come at the same moment, right after the start
                await database.LockInstallationAsync(cancellationToken).ConfigureAwait(false);
                var installation = await database.Installations.SingleAsync(cancellationToken).ConfigureAwait(false);
                if (installation.LinksTakenOverAt != null)
                {
                    return;
                }

                await CheckAsync(database, hasBuilds, cancellationToken).ConfigureAwait(false);
                installation.LinksTakenOverAt = clock.GetUtcNow();
                database.Places.AddRange(places.Select(x => new StoredPlace { Id = Guid.CreateVersion7(), Kind = x.Kind, Name = x.Name, IsKindKnown = x.IsKindKnown, LastFile = ToUtc(x.LastFile), Links = [.. x.Links.Select(Create)] }));
                if (places.Count > 0)
                {
                    scope.ServiceProvider.GetRequiredService<AuditLog>().AddChange(AuditLog.System, "Took over what runs from the tags in Dependency-Track", string.Join(", ", places.Select(x => x.Path)), before: null, string.Join('\n', places.SelectMany(x => x.Links.Select(l => $"{x.Path}: {l.Target.Path}"))));
                }

                await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    public async Task<PlaceChange> ChangeAsync(ItemKind kind, string name, string? cluster, Func<Place?, PlaceChange> change, IReadOnlyCollection<LinkTarget> running, string who, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);

        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var database = scope.ServiceProvider.GetRequiredService<VardhallDbContext>();
            var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                // Always in the same order, so two calls never wait for each other
                string[] names = [.. new[] { name, cluster }.OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
                await database.LockPlacesAsync(names, cancellationToken).ConfigureAwait(false);

                var stored = await database.Places.Include(x => x.Links).Where(x => names.Contains(x.Name)).ToListAsync(cancellationToken).ConfigureAwait(false);
                var linked = await database.Links.Where(x => x.Kind == ItemKind.Cluster).Select(x => x.Name).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
                PlaceNames.Check([.. stored.Select(Read)], linked.Select(EnvironmentTags.Normalize).ToHashSet(StringComparer.Ordinal), kind, name, cluster);

                var old = stored.Find(x => x.Name == name);
                var result = change(old == null ? null : Read(old));
                Apply(database, old, result.Place);
                var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
                result = result with { Back = running.Count == 0 ? [] : await database.TakeBackBuildsAsync(running, cancellationToken).ConfigureAwait(false) };
                if (result.Back.Count > 0)
                {
                    audit.AddChange(who, "Took a retirement back", Join(result.Back)!.Replace("\n", ", ", StringComparison.Ordinal), before: null, Join(result.Back));
                }

                // Most calls only say again what runs, because they come every week
                if (result.Added.Count + result.Removed.Count > 0)
                {
                    audit.AddChange(who, "Changed what runs", ItemPath.Create(kind, name).ToString(), Join(result.Removed), Join(result.Added));
                }

                await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (SignInSetup.IsFromDatabase(ex))
                {
                    throw new UnknownOutcomeException(ex);
                }

                return result;
            }
        }
    }

    private static async Task CheckAsync(VardhallDbContext database, bool hasBuilds, CancellationToken cancellationToken)
    {
        if (!hasBuilds && (await database.EnvironmentFiles.AnyAsync(cancellationToken).ConfigureAwait(false) || await database.RunningContainers.AnyAsync(cancellationToken).ConfigureAwait(false)))
        {
            throw new PluginFailureException("Dependency-Track shows no build at all, although environments were known before. Vardhall takes over what runs there only when it sees the builds. Does the key of the plugin still have access to them?");
        }
    }

    private static string? Join(IReadOnlyList<LinkTarget> targets) => targets.Count == 0 ? null : string.Join('\n', targets.Select(x => x.Path).Order(StringComparer.Ordinal));

    private static void Apply(VardhallDbContext database, StoredPlace? old, Place? place)
    {
        if (place == null)
        {
            if (old != null)
            {
                database.Places.Remove(old);
            }

            return;
        }

        if (old == null)
        {
            old = new StoredPlace { Id = Guid.CreateVersion7(), Kind = place.Kind, Name = place.Name, IsKindKnown = place.IsKindKnown };
            database.Places.Add(old);
        }

        (old.Kind, old.IsKindKnown, old.LastFile) = (place.Kind, place.IsKindKnown, ToUtc(place.LastFile));
        var wanted = place.Links.ToDictionary(x => x.Target.Key);
        foreach (var row in old.Links.ToList())
        {
            if (wanted.Remove(Read(row).Target.Key, out var link))
            {
                (row.DataFrom, row.RenewedAt, row.RenewedBy, row.EndsAt, row.AnnouncedAt) = (ToUtc(link.DataFrom), link.RenewedAt.ToUniversalTime(), link.RenewedBy, link.EndsAt.ToUniversalTime(), ToUtc(link.AnnouncedAt));
            }
            else
            {
                database.Links.Remove(row);
            }
        }

        foreach (var link in wanted.Values)
        {
            var row = Create(link);
            old.Links.Add(row);
            // It has an id already, so it would count as one that is stored
            database.Links.Add(row);
        }
    }

    private static Place Read(StoredPlace place) => new()
    {
        Kind = place.Kind,
        Name = place.Name,
        IsKindKnown = place.IsKindKnown,
        LastFile = place.LastFile,
        Links = [.. place.Links.Select(Read)],
    };

    private static PlaceLink Read(StoredLink link) => new()
    {
        Target = new LinkTarget(link.Kind, link.Name, link.Version),
        DataFrom = link.DataFrom,
        RenewedAt = link.RenewedAt,
        RenewedBy = link.RenewedBy,
        EndsAt = link.EndsAt,
        AnnouncedAt = link.AnnouncedAt,
    };

    private static StoredLink Create(PlaceLink link) => new()
    {
        Id = Guid.CreateVersion7(),
        Kind = link.Target.Kind,
        Name = link.Target.Name,
        Version = link.Target.Version,
        DataFrom = ToUtc(link.DataFrom),
        RenewedAt = link.RenewedAt.ToUniversalTime(),
        RenewedBy = link.RenewedBy,
        EndsAt = link.EndsAt.ToUniversalTime(),
        AnnouncedAt = ToUtc(link.AnnouncedAt),
    };

    // The database takes only times in UTC
    private static DateTimeOffset? ToUtc(DateTimeOffset? time) => time?.ToUniversalTime();
}
