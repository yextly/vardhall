using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Storage;

namespace Yextly.Vardhall.Hub.Expiry;

/// <param name="Place">The name of the environment or cluster.</param>
/// <param name="Link">As it was read. When somebody renewed it meanwhile, nothing changes.</param>
/// <param name="At">Null when it does not end soon any more.</param>
internal sealed record LinkAnnouncement(string Place, PlaceLink Link, DateTimeOffset? At);

/// <param name="Time">As it was read. When somebody renewed it meanwhile, nothing changes.</param>
/// <param name="At">Null when it does not end soon any more.</param>
internal sealed record BuildAnnouncement(BuildTime Time, DateTimeOffset? At);

/// <summary>Keeps until when the builds count, and what was announced.</summary>
internal interface IExpiryStore
{
    Task<ExpiryRecord> GetAsync(CancellationToken cancellationToken);

    /// <summary>Starts the time of these again. It never becomes shorter.</summary>
    /// <param name="builds">Those whose own time starts again.</param>
    /// <param name="links">What runs somewhere. One that was taken away meanwhile stays away.</param>
    /// <param name="endsAt">Until when they count.</param>
    /// <param name="back">Those of the builds that were inactive. The audit log names them.</param>
    /// <param name="who">The key.</param>
    /// <param name="cancellationToken">Stops it before anything changed.</param>
    /// <returns>The times of the builds as they are now.</returns>
    /// <exception cref="UnknownOutcomeException">It may have been saved.</exception>
    Task<IReadOnlyList<BuildTime>> RenewAsync(IReadOnlyCollection<LinkTarget> builds, IReadOnlyCollection<(string Place, PlaceLink Link)> links, DateTimeOffset endsAt, IReadOnlyCollection<LinkTarget> back, string who, CancellationToken cancellationToken);

    /// <summary>Gives a first time to builds that have none. The others keep theirs.</summary>
    Task AddAsync(IReadOnlyCollection<LinkTarget> builds, DateTimeOffset endsAt, CancellationToken cancellationToken);

    /// <summary>The first round. Every link counts at least as long as every build.</summary>
    Task StartAsync(DateTimeOffset linksEndAt, CancellationToken cancellationToken);

    /// <summary>Nobody could see an announcement for some time, so that time does not count. What was over before stays over.</summary>
    /// <param name="lastRoundAt">The last round before that time. When it is as long as the warning or longer, all of it starts again.</param>
    /// <param name="warning">For how long something is announced.</param>
    /// <param name="cancellationToken">Stops it before anything changed.</param>
    /// <returns>False when another round did it already.</returns>
    Task<bool> DelayAnnouncementsAsync(DateTimeOffset lastRoundAt, TimeSpan warning, CancellationToken cancellationToken);

    /// <summary>Ends a round.</summary>
    /// <param name="links">What changed about the links.</param>
    /// <param name="builds">What changed about the builds.</param>
    /// <param name="gone">Builds that are not in Dependency-Track any more, and whose time is over.</param>
    /// <param name="cancellationToken">Stops it before anything changed.</param>
    Task FinishRoundAsync(IReadOnlyList<LinkAnnouncement> links, IReadOnlyList<BuildAnnouncement> builds, IReadOnlyList<BuildTime> gone, CancellationToken cancellationToken);
}

/// <summary>For a test installation, which has no database.</summary>
internal sealed class MemoryExpiryStore(IPlaceStore places, TimeProvider clock) : IExpiryStore
{
    private readonly MemoryPlaceStore _places = (MemoryPlaceStore)places;
    private readonly Lock _lock = new();
    private ExpiryRecord _record = new();

    public Task<ExpiryRecord> GetAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return Task.FromResult(_record);
        }
    }

    public async Task<IReadOnlyList<BuildTime>> RenewAsync(IReadOnlyCollection<LinkTarget> builds, IReadOnlyCollection<(string Place, PlaceLink Link)> links, DateTimeOffset endsAt, IReadOnlyCollection<LinkTarget> back, string who, CancellationToken cancellationToken)
    {
        var keys = links.Select(x => (x.Place, x.Link.Target.Key)).ToHashSet();
        _places.ChangeLinks((place, x) => keys.Contains((place, x.Target.Key)) ? x with { EndsAt = x.EndsAt > endsAt ? x.EndsAt : endsAt, RenewedAt = clock.GetUtcNow(), RenewedBy = who, AnnouncedAt = null } : x);
        await Change(x =>
        {
            foreach (var build in builds)
            {
                var end = x.GetValueOrDefault(build.Key) is { } known && (known.EndsAt > endsAt) ? known.EndsAt : endsAt;
                x[build.Key] = new BuildTime(build, end, clock.GetUtcNow(), who, null);
            }
        }).ConfigureAwait(false);
        var times = (await GetAsync(cancellationToken).ConfigureAwait(false)).Builds;
        return [.. builds.Select(x => times[x.Key])];
    }

    public Task AddAsync(IReadOnlyCollection<LinkTarget> builds, DateTimeOffset endsAt, CancellationToken cancellationToken) =>
        Change(x =>
        {
            foreach (var build in builds)
            {
                x.TryAdd(build.Key, new BuildTime(build, endsAt, clock.GetUtcNow(), AuditLog.System, null));
            }
        });

    public Task StartAsync(DateTimeOffset linksEndAt, CancellationToken cancellationToken)
    {
        _places.ChangeLinks((_, x) => x.EndsAt < linksEndAt ? x with { EndsAt = linksEndAt } : x);
        return Change(_ => { }, x => x with { StartedAt = clock.GetUtcNow(), LastRoundAt = clock.GetUtcNow() });
    }

    public async Task<bool> DelayAnnouncementsAsync(DateTimeOffset lastRoundAt, TimeSpan warning, CancellationToken cancellationToken)
    {
        var (now, gap) = (clock.GetUtcNow(), clock.GetUtcNow() - lastRoundAt);
        DateTimeOffset? Delay(DateTimeOffset? announced, DateTimeOffset end) =>
            (announced == null) || ((end <= lastRoundAt) && (announced + warning <= lastRoundAt)) ? announced : gap >= warning ? now : announced + gap;
        _places.ChangeLinks((_, x) => x with { AnnouncedAt = Delay(x.AnnouncedAt, x.EndsAt) });
        await Change(
            x =>
            {
                foreach (var (key, time) in x.ToList())
                {
                    x[key] = time with { AnnouncedAt = Delay(time.AnnouncedAt, time.EndsAt) };
                }
            },
            x => x with { LastRoundAt = now }).ConfigureAwait(false);
        return true;
    }

    public Task FinishRoundAsync(IReadOnlyList<LinkAnnouncement> links, IReadOnlyList<BuildAnnouncement> builds, IReadOnlyList<BuildTime> gone, CancellationToken cancellationToken)
    {
        var announced = links.ToDictionary(x => (x.Place, x.Link.Target.Key));
        _places.ChangeLinks((place, x) => announced.TryGetValue((place, x.Target.Key), out var change) && (change.Link.EndsAt == x.EndsAt) && (change.Link.RenewedAt == x.RenewedAt) ? x with { AnnouncedAt = change.At } : x);
        return Change(
            x =>
            {
                foreach (var change in builds.Where(b => IsSame(x.GetValueOrDefault(b.Time.Build.Key), b.Time)))
                {
                    x[change.Time.Build.Key] = x[change.Time.Build.Key] with { AnnouncedAt = change.At };
                }

                foreach (var time in gone.Where(b => IsSame(x.GetValueOrDefault(b.Build.Key), b)))
                {
                    x.Remove(time.Build.Key);
                }
            },
            x => x with { LastRoundAt = clock.GetUtcNow() });
    }

    private static bool IsSame(BuildTime? now, BuildTime read) => (now?.EndsAt == read.EndsAt) && (now.RenewedAt == read.RenewedAt);

    private Task Change(Action<Dictionary<(ItemKind, (string, string?)), BuildTime>> change, Func<ExpiryRecord, ExpiryRecord>? finish = null)
    {
        lock (_lock)
        {
            var builds = new Dictionary<(ItemKind, (string, string?)), BuildTime>(_record.Builds);
            change(builds);
            _record = (finish?.Invoke(_record) ?? _record) with { Builds = builds };
        }

        return Task.CompletedTask;
    }
}

internal sealed class DatabaseExpiryStore(IServiceScopeFactory scopes, TimeProvider clock) : IExpiryStore
{
    public async Task<ExpiryRecord> GetAsync(CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var database = scope.ServiceProvider.GetRequiredService<VardhallDbContext>();
            var state = await database.Expiry.AsNoTracking().SingleAsync(cancellationToken).ConfigureAwait(false);
            var builds = await database.Builds.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
            return new ExpiryRecord
            {
                Mode = state.Mode,
                ChangedBy = state.ChangedBy,
                ChangedAt = state.ChangedAt,
                StartedAt = state.StartedAt,
                LastRoundAt = state.LastRoundAt,
                Builds = builds.Select(Read).ToDictionary(x => x.Build.Key),
            };
        }
    }

    public async Task<IReadOnlyList<BuildTime>> RenewAsync(IReadOnlyCollection<LinkTarget> builds, IReadOnlyCollection<(string Place, PlaceLink Link)> links, DateTimeOffset endsAt, IReadOnlyCollection<LinkTarget> back, string who, CancellationToken cancellationToken)
    {
        IReadOnlyList<BuildTime> times = [];
        await UseAsync(
            async (x, audit) =>
            {
                var (now, end) = (clock.GetUtcNow().ToUniversalTime(), endsAt.ToUniversalTime());
                // "vardhall link" calculates the new end from the one that it read
                await x.LockPlacesAsync([.. links.Select(l => l.Place).Distinct(StringComparer.Ordinal)], cancellationToken).ConfigureAwait(false);
                foreach (var (id, _, _) in await FindAsync(x, links, cancellationToken).ConfigureAwait(false))
                {
                    await x.Links.Where(l => l.Id == id)
                        .ExecuteUpdateAsync(l => l.SetProperty(p => p.EndsAt, p => p.EndsAt > end ? p.EndsAt : end).SetProperty(p => p.RenewedAt, now).SetProperty(p => p.RenewedBy, who).SetProperty(p => p.AnnouncedAt, (DateTimeOffset?)null), cancellationToken)
                        .ConfigureAwait(false);
                }

                await x.KeepBuildsAsync(Create(builds, endsAt, who), isRenewed: true, cancellationToken).ConfigureAwait(false);
                var (keys, wanted) = (builds.Select(b => b.Key.Key.Name).Distinct(StringComparer.Ordinal).ToList(), builds.Select(b => b.Key).ToHashSet());
                times = [.. (await x.Builds.AsNoTracking().Where(b => keys.Contains(b.Key)).ToListAsync(cancellationToken).ConfigureAwait(false)).Select(Read).Where(b => wanted.Contains(b.Build.Key))];
                // The others only count for longer, and that comes every week
                if (back.Count > 0)
                {
                    List<string> paths = [.. back.Select(b => b.Path).Order(StringComparer.Ordinal)];
                    audit.AddChange(who, "Brought back by renewing", string.Join(", ", paths), before: null, string.Join('\n', paths));
                }
            },
            cancellationToken).ConfigureAwait(false);
        return times;
    }

    public Task AddAsync(IReadOnlyCollection<LinkTarget> builds, DateTimeOffset endsAt, CancellationToken cancellationToken) =>
        UseAsync(x => x.KeepBuildsAsync(Create(builds, endsAt, AuditLog.System), isRenewed: false, cancellationToken), cancellationToken);

    public Task StartAsync(DateTimeOffset linksEndAt, CancellationToken cancellationToken) => UseAsync(
        async x =>
        {
            var (now, end) = (clock.GetUtcNow().ToUniversalTime(), linksEndAt.ToUniversalTime());
            // Always first, so two rounds never wait for each other
            await x.LockExpiryAsync(cancellationToken).ConfigureAwait(false);
            await LockAllAsync(x, cancellationToken).ConfigureAwait(false);
            await x.Links.Where(l => l.EndsAt < end).ExecuteUpdateAsync(l => l.SetProperty(p => p.EndsAt, end), cancellationToken).ConfigureAwait(false);
            await x.Expiry.Where(e => e.StartedAt == null).ExecuteUpdateAsync(e => e.SetProperty(p => p.StartedAt, now).SetProperty(p => p.LastRoundAt, now), cancellationToken).ConfigureAwait(false);
        },
        cancellationToken);

    public async Task<bool> DelayAnnouncementsAsync(DateTimeOffset lastRoundAt, TimeSpan warning, CancellationToken cancellationToken)
    {
        var isDone = false;
        await UseAsync(
            async x =>
            {
                await x.LockExpiryAsync(cancellationToken).ConfigureAwait(false);
                var last = lastRoundAt.ToUniversalTime();
                if (!await x.Expiry.AnyAsync(e => e.LastRoundAt == last, cancellationToken).ConfigureAwait(false))
                {
                    return;
                }

                var now = clock.GetUtcNow().ToUniversalTime();
                // What was announced for the whole time before that, and is over
                var (gap, before) = (now - last, last - warning);
                await LockAllAsync(x, cancellationToken).ConfigureAwait(false);
                var links = x.Links.Where(l => (l.AnnouncedAt != null) && ((l.EndsAt > last) || (l.AnnouncedAt > before)));
                var builds = x.Builds.Where(b => (b.AnnouncedAt != null) && ((b.EndsAt > last) || (b.AnnouncedAt > before)));
                if (gap >= warning)
                {
                    await links.ExecuteUpdateAsync(l => l.SetProperty(p => p.AnnouncedAt, now), cancellationToken).ConfigureAwait(false);
                    await builds.ExecuteUpdateAsync(b => b.SetProperty(p => p.AnnouncedAt, now), cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await links.ExecuteUpdateAsync(l => l.SetProperty(p => p.AnnouncedAt, p => p.AnnouncedAt + gap), cancellationToken).ConfigureAwait(false);
                    await builds.ExecuteUpdateAsync(b => b.SetProperty(p => p.AnnouncedAt, p => p.AnnouncedAt + gap), cancellationToken).ConfigureAwait(false);
                }

                await FinishAsync(x, now, cancellationToken).ConfigureAwait(false);
                isDone = true;
            },
            cancellationToken).ConfigureAwait(false);
        return isDone;
    }

    public Task FinishRoundAsync(IReadOnlyList<LinkAnnouncement> links, IReadOnlyList<BuildAnnouncement> builds, IReadOnlyList<BuildTime> gone, CancellationToken cancellationToken) => UseAsync(
        async x =>
        {
            await x.LockExpiryAsync(cancellationToken).ConfigureAwait(false);
            await x.LockPlacesAsync([.. links.Select(l => l.Place).Distinct(StringComparer.Ordinal)], cancellationToken).ConfigureAwait(false);
            var times = links.ToDictionary(l => (l.Place, l.Link.Target.Key), l => l.At);
            foreach (var (id, key, link) in await FindAsync(x, [.. links.Select(l => (l.Place, l.Link))], cancellationToken).ConfigureAwait(false))
            {
                // Somebody can take it away or renew it at the same moment
                var (at, end, renewed) = (times[key], link.EndsAt.ToUniversalTime(), link.RenewedAt.ToUniversalTime());
                await x.Links.Where(l => (l.Id == id) && (l.EndsAt == end) && (l.RenewedAt == renewed)).ExecuteUpdateAsync(l => l.SetProperty(p => p.AnnouncedAt, at), cancellationToken).ConfigureAwait(false);
            }

            // Many builds got their time at the same moment, so many are announced together
            foreach (var group in builds.GroupBy(b => b.At))
            {
                await x.AnnounceBuildsAsync(Create([.. group.Select(b => b.Time)]), group.Key?.ToUniversalTime(), cancellationToken).ConfigureAwait(false);
            }

            await x.ForgetBuildsAsync(Create(gone), cancellationToken).ConfigureAwait(false);
            await FinishAsync(x, clock.GetUtcNow().ToUniversalTime(), cancellationToken).ConfigureAwait(false);
        },
        cancellationToken);

    /// <summary>The changes of all places and builds wait, so none of them waits for this and holds something too.</summary>
    private static async Task LockAllAsync(VardhallDbContext database, CancellationToken cancellationToken)
    {
        await database.LockPlacesAsync(await database.Places.Select(x => x.Name).ToListAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        await database.LockBuildsAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <returns>Always in the same order, so two calls never wait for each other.</returns>
    private static async Task<IReadOnlyList<(Guid Id, (string Place, (ItemKind Kind, (string Name, string? Version) Key) Target) Key, PlaceLink Link)>> FindAsync(VardhallDbContext database, IReadOnlyCollection<(string Place, PlaceLink Link)> links, CancellationToken cancellationToken)
    {
        if (links.Count == 0)
        {
            return [];
        }

        var names = links.Select(x => x.Place).Distinct(StringComparer.Ordinal).ToList();
        var places = await database.Places.AsNoTracking().Include(x => x.Links).Where(x => names.Contains(x.Name)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = places.SelectMany(p => p.Links.Select(l => (Key: (p.Name, new LinkTarget(l.Kind, l.Name, l.Version).Key), l.Id))).ToDictionary(x => x.Key, x => x.Id);
        return [.. links.Select(x => (Key: (x.Place, x.Link.Target.Key), x.Link)).Where(x => ids.ContainsKey(x.Key)).Select(x => (Id: ids[x.Key], x.Key, x.Link)).OrderBy(x => x.Id)];
    }

    private static BuildTime Read(StoredBuild build) => new(new LinkTarget(build.Kind, build.Name, build.Version), build.EndsAt, build.RenewedAt, build.RenewedBy, build.AnnouncedAt);

    private static Task<int> FinishAsync(VardhallDbContext database, DateTimeOffset now, CancellationToken cancellationToken) =>
        database.Expiry.ExecuteUpdateAsync(x => x.SetProperty(p => p.LastRoundAt, now), cancellationToken);

    private List<StoredBuild> Create(IReadOnlyCollection<LinkTarget> builds, DateTimeOffset endsAt, string who) =>
        [.. builds.DistinctBy(x => x.Key).Select(x => new StoredBuild { Kind = x.Kind, Key = x.Key.Key.Name, Version = x.Version ?? "", Name = x.Name, EndsAt = endsAt.ToUniversalTime(), RenewedAt = clock.GetUtcNow().ToUniversalTime(), RenewedBy = who })];

    private static List<StoredBuild> Create(IEnumerable<BuildTime> times) =>
        [.. times.Select(x => new StoredBuild { Kind = x.Build.Kind, Key = x.Build.Key.Key.Name, Version = x.Build.Version ?? "", Name = x.Build.Name, EndsAt = x.EndsAt.ToUniversalTime(), RenewedAt = x.RenewedAt.ToUniversalTime(), RenewedBy = x.RenewedBy })];

    private Task UseAsync(Func<VardhallDbContext, Task> change, CancellationToken cancellationToken) => UseAsync((x, _) => change(x), cancellationToken);

    private async Task UseAsync(Func<VardhallDbContext, AuditLog, Task> change, CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var database = scope.ServiceProvider.GetRequiredService<VardhallDbContext>();
            var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                await change(database, scope.ServiceProvider.GetRequiredService<AuditLog>()).ConfigureAwait(false);
                await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (SignInSetup.IsFromDatabase(ex))
                {
                    throw new UnknownOutcomeException(ex);
                }
            }
        }
    }
}
