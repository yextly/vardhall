using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Collector;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Storage;

namespace Yextly.Vardhall.Hub.Links;

/// <summary>Keeps what runs in each environment and cluster, and on each VM. Nothing else knows it.</summary>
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

    /// <summary>Changes the links that name a device as the application that it was before Vardhall knew VMs. Two callers can do it at the same time.</summary>
    /// <param name="devices">Their names and versions, which no application has.</param>
    /// <param name="cancellationToken">Stops it before anything changed.</param>
    /// <returns>Whether there was one.</returns>
    Task<bool> NameDevicesAsync(IReadOnlySet<(string Name, string? Version)> devices, CancellationToken cancellationToken);

    /// <summary>Changes one place. Only a call for the same place, or for its cluster or VMs, waits meanwhile.</summary>
    /// <param name="kind">Whether it is an environment, a cluster or a VM.</param>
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

/// <summary>The pages show an environment, a cluster and a VM by their name only, so no name can be two of them.</summary>
internal static class PlaceNames
{
    /// <param name="known">The places with one of the names.</param>
    /// <param name="linked">The clusters and VMs that some place has.</param>
    /// <param name="named">What the call says about each name. The first one is the place that is changed.</param>
    public static void Check(IReadOnlyList<Place> known, IEnumerable<LinkTarget> linked, IReadOnlyList<(ItemKind Kind, string Name)> named)
    {
        ArgumentNullException.ThrowIfNull(known);
        ArgumentNullException.ThrowIfNull(linked);
        ArgumentNullException.ThrowIfNull(named);

        var others = known.Where(x => x.IsKindKnown).Select(x => (x.Kind, x.Name)).Concat(linked.Select(x => (x.Kind, Name: EnvironmentTags.Normalize(x.Name)))).Concat(named).ToLookup(x => x.Name, StringComparer.Ordinal);
        foreach (var (kind, name) in named)
        {
            if (others[name].FirstOrDefault(x => x.Kind != kind) is { Name: not null } other)
            {
                Fail(other, kind, name);
            }
        }
    }

    /// <summary>The same for the SBOMs of clusters and VMs. What is there already can go on, or an old device would stop its reports.</summary>
    /// <param name="snapshot">The builds and places as they are now.</param>
    /// <param name="kind">What the call says about the names.</param>
    /// <param name="names">The names in small letters.</param>
    public static void Check(Snapshot snapshot, ItemKind kind, params IReadOnlyCollection<string> names)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(names);

        // Only an SBOM or a link without a version says for sure that it is a VM
        var known = snapshot.Usage.Places.Select(x => (x.Kind, x.Name, IsSure: true))
            .Concat(snapshot.Usage.Places.SelectMany(x => x.Links).Where(x => x.Target.Kind is ItemKind.Cluster or ItemKind.Vm).Select(x => (x.Target.Kind, x.Target.Name, IsSure: x.Target.Version == null)))
            .Concat(snapshot.Projects.Where(x => x.IsCluster || x.IsVm).Select(x => (x.Kind, x.Name, IsSure: x.IsCluster || (x.Version == null))))
            .ToLookup(x => EnvironmentTags.Normalize(x.Name), StringComparer.Ordinal);
        foreach (var name in names)
        {
            var isThere = known[name].Any(x => x.IsSure && ((x.Kind == ItemKind.Vm) == (kind == ItemKind.Vm)));
            if (!isThere && (known[name].FirstOrDefault(x => (x.Kind == ItemKind.Vm) != (kind == ItemKind.Vm)) is { Name: not null } other))
            {
                Fail((other.Kind, other.Name), kind, name);
            }
        }
    }

    private static void Fail((ItemKind Kind, string Name) other, ItemKind kind, string name) =>
        throw new CollectionException($"{ItemPath.Create(other.Kind, other.Name)} is there already, so {ItemPath.Create(kind, name)} cannot be. An environment, a cluster and a VM cannot have the same name.");

    /// <summary>The place that a call is about, with the cluster and the VMs that it names.</summary>
    public static IReadOnlyList<(ItemKind Kind, string Name)> GetNamed(ItemKind kind, string name, string? cluster, IEnumerable<LinkTarget> running) =>
        [(kind, name), .. cluster == null ? Enumerable.Empty<(ItemKind, string)>() : [(ItemKind.Cluster, cluster)], .. running.Where(IsPlace).Where(x => x.Kind == ItemKind.Vm).Select(x => (x.Kind, EnvironmentTags.Normalize(x.Name)))];

    /// <summary>Whether something that runs somewhere is a place too. An old device can have the name of one.</summary>
    public static bool IsPlace(LinkTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.Kind is ItemKind.Cluster || ((target.Kind == ItemKind.Vm) && string.IsNullOrEmpty(target.Version));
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

    public Task<bool> NameDevicesAsync(IReadOnlySet<(string Name, string? Version)> devices, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            var changes = (_places ?? []).Select(x => PlaceEditor.NameDevices(x, devices)).ToList();
            _places = _places == null ? null : [.. changes.Select(x => x.Place!)];
            return Task.FromResult(changes.Exists(x => x.Added.Count > 0));
        }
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
            PlaceNames.Check(places, places.SelectMany(x => x.Links).Select(x => x.Target).Where(PlaceNames.IsPlace), PlaceNames.GetNamed(kind, name, cluster, running));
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

    public async Task<bool> NameDevicesAsync(IReadOnlySet<(string Name, string? Version)> devices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(devices);

        if (devices.Count == 0)
        {
            return false;
        }

        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var database = scope.ServiceProvider.GetRequiredService<VardhallDbContext>();
            // Without a lock, because there is almost never one
            var links = await database.Places.Where(x => x.Kind != ItemKind.Vm).SelectMany(x => x.Links.Where(l => l.Kind == ItemKind.Application).Select(l => new { Place = x.Name, l.Name, l.Version })).ToListAsync(cancellationToken).ConfigureAwait(false);
            string[] names = [.. links.Where(x => devices.Contains(BundleLinks.GetKey(x.Name, x.Version))).Select(x => x.Place).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
            if (names.Length == 0)
            {
                return false;
            }

            var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                await database.LockPlacesAsync(names, cancellationToken).ConfigureAwait(false);
                var stored = await database.Places.Include(x => x.Links).Where(x => names.Contains(x.Name)).OrderBy(x => x.Name).ToListAsync(cancellationToken).ConfigureAwait(false);
                var changes = stored.Select(x => (Old: x, Change: PlaceEditor.NameDevices(Read(x), devices))).Where(x => x.Change.Added.Count > 0).ToList();
                foreach (var (old, change) in changes)
                {
                    Apply(database, old, change.Place);
                }

                if (changes.Count > 0)
                {
                    string Describe(Func<PlaceChange, IReadOnlyList<LinkTarget>> get) => string.Join('\n', changes.SelectMany(x => get(x.Change).Select(t => $"{x.Change.Place!.Path}: {t.Path}")));
                    scope.ServiceProvider.GetRequiredService<AuditLog>().AddChange(AuditLog.System, "Changed links to old devices, which are VMs now", string.Join(", ", changes.Select(x => x.Change.Place!.Path)), Describe(x => x.Removed), Describe(x => x.Added));
                    await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                }

                return true;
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
                var named = PlaceNames.GetNamed(kind, name, cluster, running);
                string[] names = [.. named.Select(x => x.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
                await database.LockPlacesAsync(names, cancellationToken).ConfigureAwait(false);

                var stored = await database.Places.Include(x => x.Links).Where(x => names.Contains(x.Name)).ToListAsync(cancellationToken).ConfigureAwait(false);
                var linked = await database.Links.Where(x => (x.Kind == ItemKind.Cluster) || ((x.Kind == ItemKind.Vm) && (x.Version == null))).Select(x => new { x.Kind, x.Name }).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
                PlaceNames.Check([.. stored.Select(Read)], linked.Select(x => new LinkTarget(x.Kind, x.Name, null)), named);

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
