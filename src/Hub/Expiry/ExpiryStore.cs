using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Collector;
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

    /// <summary>What an earlier version kept as a tag. Does nothing when it was done before.</summary>
    /// <param name="builds">Those with the tag.</param>
    /// <param name="endsAt">Until then, the pages say that they become inactive.</param>
    /// <param name="cancellationToken">Stops it before anything changed.</param>
    Task TakeOverRetirementsAsync(IReadOnlyCollection<Retirement> builds, DateTimeOffset endsAt, CancellationToken cancellationToken);

    /// <summary>Ends all of these at once, or none of them.</summary>
    /// <param name="builds">They become inactive when nothing that runs has them inside.</param>
    /// <param name="places">The environments, clusters and VMs that disappear, with what runs there.</param>
    /// <param name="who">The key. The entry in the audit log is saved together with it.</param>
    /// <param name="cancellationToken">Stops it before anything changed.</param>
    /// <exception cref="CollectionException">Meanwhile, somebody reported that one of the builds, clusters or VMs runs somewhere else.</exception>
    /// <exception cref="UnknownOutcomeException">It may have been saved.</exception>
    Task RetireAsync(IReadOnlyCollection<Retirement> builds, IReadOnlyCollection<Place> places, string who, CancellationToken cancellationToken);

    /// <summary>The opposite, for builds. One that is not retired stays as it is.</summary>
    /// <param name="builds">Those that count again.</param>
    /// <param name="endsAt">Until when they count by themselves. Null when Dependency-Track does not have them any more.</param>
    /// <param name="who">The key.</param>
    /// <param name="cancellationToken">Stops it before anything changed.</param>
    /// <exception cref="UnknownOutcomeException">It may have been saved.</exception>
    Task TakeBackAsync(IReadOnlyCollection<LinkTarget> builds, DateTimeOffset? endsAt, string who, CancellationToken cancellationToken);

    /// <summary>Records what a round changed in Dependency-Track.</summary>
    /// <param name="ended">Those that are inactive now, because their time is over.</param>
    /// <param name="back">Those that are active again.</param>
    /// <param name="cancellationToken">Stops it.</param>
    Task RecordRoundAsync(IReadOnlyCollection<LinkTarget> ended, IReadOnlyCollection<LinkTarget> back, CancellationToken cancellationToken);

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
    /// <param name="over">The reports that ended since the last round, for the audit log.</param>
    /// <param name="at">The time that all of this was calculated for. The next round goes on from there.</param>
    /// <param name="cancellationToken">Stops it before anything changed.</param>
    Task FinishRoundAsync(IReadOnlyList<LinkAnnouncement> links, IReadOnlyList<BuildAnnouncement> builds, IReadOnlyList<BuildTime> gone, IReadOnlyList<LinkEnd> over, DateTimeOffset at, CancellationToken cancellationToken);
}

/// <summary>For a test installation, which has no database.</summary>
internal sealed class MemoryExpiryStore : IExpiryStore
{
    private readonly MemoryPlaceStore _places;
    private readonly TimeProvider _clock;
    private readonly Lock _lock = new();
    private ExpiryRecord _record = new();

    public MemoryExpiryStore(IPlaceStore places, TimeProvider clock)
    {
        (_places, _clock) = ((MemoryPlaceStore)places, clock);
        // What a report brings back is saved together with it
        _places.TakeBack = TakeBack;
    }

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
        _places.ChangeLinks((place, x) => keys.Contains((place, x.Target.Key)) ? x with { EndsAt = x.EndsAt > endsAt ? x.EndsAt : endsAt, RenewedAt = _clock.GetUtcNow(), RenewedBy = who, AnnouncedAt = null } : x);
        await Change(x =>
        {
            foreach (var build in builds)
            {
                var end = x.GetValueOrDefault(build.Key) is { } known && (known.EndsAt > endsAt) ? known.EndsAt : endsAt;
                x[build.Key] = new BuildTime(build, end, _clock.GetUtcNow(), who, null) { RetiredAt = x.GetValueOrDefault(build.Key)?.RetiredAt, RetiredBy = x.GetValueOrDefault(build.Key)?.RetiredBy };
            }
        }).ConfigureAwait(false);
        var times = (await GetAsync(cancellationToken).ConfigureAwait(false)).Builds;
        return [.. builds.Select(x => times[x.Key])];
    }

    public Task TakeOverRetirementsAsync(IReadOnlyCollection<Retirement> builds, DateTimeOffset endsAt, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return _record.HasRetirements ? Task.CompletedTask : Change(x => Retire(x, builds, endsAt, _clock.GetUtcNow(), AuditLog.System), x => x with { HasRetirements = true });
        }
    }

    public Task RetireAsync(IReadOnlyCollection<Retirement> builds, IReadOnlyCollection<Place> places, string who, CancellationToken cancellationToken)
    {
        _places.Remove([.. places.Select(x => x.Name)]);
        return Change(x => Retire(x, builds, _clock.GetUtcNow(), null, who));
    }

    public Task TakeBackAsync(IReadOnlyCollection<LinkTarget> builds, DateTimeOffset? endsAt, string who, CancellationToken cancellationToken) =>
        Change(x =>
        {
            foreach (var build in builds)
            {
                if (x.GetValueOrDefault(build.Key) is { RetiredAt: not null } time)
                {
                    x[build.Key] = endsAt is { } end ? new BuildTime(build, end, _clock.GetUtcNow(), who, null) : TakeBack(time);
                }
            }
        });

    public Task RecordRoundAsync(IReadOnlyCollection<LinkTarget> ended, IReadOnlyCollection<LinkTarget> back, CancellationToken cancellationToken) => Task.CompletedTask;

    private static BuildTime TakeBack(BuildTime time) => time with { RetiredAt = null, RetiredBy = null, RetiredLines = [], RetiredImport = null, AnnouncedAt = null };

    private List<LinkTarget> TakeBack(IReadOnlyCollection<LinkTarget> targets)
    {
        List<LinkTarget> back = [.. _record.Builds.Values.Where(x => (x.RetiredAt != null) && targets.Any(t => t.IsFor(x.Build))).Select(x => x.Build)];
        Change(x =>
        {
            foreach (var build in back)
            {
                x[build.Key] = TakeBack(x[build.Key]);
            }
        });
        return back;
    }

    private void Retire(Dictionary<(ItemKind, (string, string?)), BuildTime> times, IReadOnlyCollection<Retirement> builds, DateTimeOffset endsAt, DateTimeOffset? announcedAt, string who)
    {
        var now = _clock.GetUtcNow();
        foreach (var (build, lines, lastImport) in builds.Where(x => times.GetValueOrDefault(x.Build.Key) is not { RetiredAt: not null } time || ((time.RetiredBy == AuditLog.System) && (who != AuditLog.System))))
        {
            times[build.Key] = (times.GetValueOrDefault(build.Key) ?? new BuildTime(build, now, now, who, null)) with { EndsAt = endsAt, AnnouncedAt = announcedAt, RetiredAt = now, RetiredBy = who, RetiredLines = lines, RetiredImport = lastImport };
        }
    }

    public Task AddAsync(IReadOnlyCollection<LinkTarget> builds, DateTimeOffset endsAt, CancellationToken cancellationToken) =>
        Change(x =>
        {
            foreach (var build in builds)
            {
                x.TryAdd(build.Key, new BuildTime(build, endsAt, _clock.GetUtcNow(), AuditLog.System, null));
            }
        });

    public Task StartAsync(DateTimeOffset linksEndAt, CancellationToken cancellationToken)
    {
        _places.ChangeLinks((_, x) => x.EndsAt < linksEndAt ? x with { EndsAt = linksEndAt } : x);
        return Change(_ => { }, x => x with { StartedAt = _clock.GetUtcNow(), LastRoundAt = _clock.GetUtcNow() });
    }

    public async Task<bool> DelayAnnouncementsAsync(DateTimeOffset lastRoundAt, TimeSpan warning, CancellationToken cancellationToken)
    {
        var (now, gap) = (_clock.GetUtcNow(), _clock.GetUtcNow() - lastRoundAt);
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

    public Task FinishRoundAsync(IReadOnlyList<LinkAnnouncement> links, IReadOnlyList<BuildAnnouncement> builds, IReadOnlyList<BuildTime> gone, IReadOnlyList<LinkEnd> over, DateTimeOffset at, CancellationToken cancellationToken)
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
            x => x with { LastRoundAt = at });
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
                HasRetirements = state.RetirementsTakenOverAt != null,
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
                    Record(audit, who, "Brought back by renewing", back);
                }
            },
            cancellationToken).ConfigureAwait(false);
        return times;
    }

    public Task TakeOverRetirementsAsync(IReadOnlyCollection<Retirement> builds, DateTimeOffset endsAt, CancellationToken cancellationToken) => UseAsync(
        async (x, audit) =>
        {
            // A command and the worker can do it at the same moment
            await x.LockExpiryAsync(cancellationToken).ConfigureAwait(false);
            var now = clock.GetUtcNow().ToUniversalTime();
            if (await x.Expiry.Where(e => e.RetirementsTakenOverAt == null).ExecuteUpdateAsync(e => e.SetProperty(p => p.RetirementsTakenOverAt, now), cancellationToken).ConfigureAwait(false) == 0)
            {
                return;
            }

            await x.RetireBuildsAsync(Create(builds, endsAt, AuditLog.System), now, now, cancellationToken).ConfigureAwait(false);
            if (builds.Count > 0)
            {
                Record(audit, AuditLog.System, "Took over what is retired from the tags in Dependency-Track", [.. builds.Select(b => b.Build)]);
            }
        },
        cancellationToken);

    public Task RetireAsync(IReadOnlyCollection<Retirement> builds, IReadOnlyCollection<Place> places, string who, CancellationToken cancellationToken) => UseAsync(
        async (x, audit) =>
        {
            string[] names = [.. places.Select(p => p.Name).Order(StringComparer.Ordinal)];
            // A cluster and a VM are places too, also when the hub knew nothing that runs there
            var named = builds.Where(b => b.Build.Kind is ItemKind.Cluster or ItemKind.Vm).Select(b => EnvironmentTags.Normalize(b.Build.Name)).Except(names, StringComparer.Ordinal).ToList();
            await x.LockPlacesAsync([.. names, .. named], cancellationToken).ConfigureAwait(false);
            // Before the links are read. A report that takes one of the builds back has to be done, or waits and sees that it is retired
            await x.LockBuildsAsync(cancellationToken).ConfigureAwait(false);
            if ((await x.Places.AsNoTracking().Where(p => named.Contains(p.Name)).ToListAsync(cancellationToken).ConfigureAwait(false)).Find(p => builds.Any(b => (b.Build.Kind == p.Kind) && (EnvironmentTags.Normalize(b.Build.Name) == p.Name))) is { } place)
            {
                throw new CollectionException($"Somebody just reported what {ItemPath.Create(place.Kind, place.Name)} runs.");
            }

            var stored = await x.Places.Include(p => p.Links).Where(p => names.Contains(p.Name)).ToListAsync(cancellationToken).ConfigureAwait(false);
            var now = clock.GetUtcNow().ToUniversalTime();
            // An environment is on a cluster, or has a VM, also when its report is over. A build does not run any more then
            var others = await x.Places.AsNoTracking().Where(p => !names.Contains(p.Name)).SelectMany(p => p.Links.Where(l => (l.Kind == ItemKind.Cluster) || (l.Kind == ItemKind.Vm) || (l.EndsAt > now)).Select(l => new { p.Kind, Place = p.Name, Target = new LinkTarget(l.Kind, l.Name, l.Version) })).ToListAsync(cancellationToken).ConfigureAwait(false);
            List<LinkTarget> chosen = [.. places.Where(p => p.Kind is ItemKind.Cluster or ItemKind.Vm).Select(p => new LinkTarget(p.Kind, p.Name, null)), .. builds.Select(b => b.Build)];
            if (others.Find(o => chosen.Exists(o.Target.IsFor)) is { } other)
            {
                throw new CollectionException($"Somebody just reported that {other.Target.Path} is still needed by {ItemPath.Create(other.Kind, other.Place)}.");
            }

            x.Places.RemoveRange(stored);
            var ended = await x.RetireBuildsAsync(Create(builds, now, who), now, null, cancellationToken).ConfigureAwait(false) > 0 ? builds : [];
            if (stored.Count + ended.Count == 0)
            {
                // Somebody else did it since the hub read them
                return;
            }

            // An environment cannot come back by itself, so what ran there is written down
            List<string> paths = [.. stored.Select(p => ItemPath.Create(p.Kind, p.Name).ToString()), .. ended.Select(b => b.Build.Path)];
            var before = stored.SelectMany(p => p.Links.Select(l => $"{ItemPath.Create(p.Kind, p.Name)}: {new LinkTarget(l.Kind, l.Name, l.Version).Path}")).Order(StringComparer.Ordinal);
            audit.AddChange(who, "Retired", string.Join(", ", paths), string.Join('\n', before.Concat(ended.Select(b => b.Build.Path).Order(StringComparer.Ordinal))), after: null);
        },
        cancellationToken);

    public Task TakeBackAsync(IReadOnlyCollection<LinkTarget> builds, DateTimeOffset? endsAt, string who, CancellationToken cancellationToken) => UseAsync(
        async (x, audit) =>
        {
            var (now, end, back) = (clock.GetUtcNow().ToUniversalTime(), endsAt?.ToUniversalTime(), new List<LinkTarget>());
            foreach (var build in Sort(builds))
            {
                var (kind, (key, version)) = build.Key;
                var row = x.Builds.Where(b => (b.Kind == kind) && (b.Key == key) && (b.Version == version) && (b.RetiredAt != null));
                var changed = end is { } until
                    ? await row.ExecuteUpdateAsync(b => b.SetProperty(p => p.RetiredAt, (DateTimeOffset?)null).SetProperty(p => p.RetiredBy, (string?)null).SetProperty(p => p.RetiredLines, (string?)null).SetProperty(p => p.RetiredImport, (DateTimeOffset?)null).SetProperty(p => p.AnnouncedAt, (DateTimeOffset?)null).SetProperty(p => p.EndsAt, until).SetProperty(p => p.RenewedAt, now).SetProperty(p => p.RenewedBy, who), cancellationToken).ConfigureAwait(false)
                    : await row.ExecuteUpdateAsync(b => b.SetProperty(p => p.RetiredAt, (DateTimeOffset?)null).SetProperty(p => p.RetiredBy, (string?)null).SetProperty(p => p.RetiredLines, (string?)null).SetProperty(p => p.RetiredImport, (DateTimeOffset?)null).SetProperty(p => p.AnnouncedAt, (DateTimeOffset?)null), cancellationToken).ConfigureAwait(false);
                if (changed > 0)
                {
                    back.Add(build);
                }
            }

            if (back.Count > 0)
            {
                Record(audit, who, "Took a retirement back", back);
            }
        },
        cancellationToken);

    public Task RecordRoundAsync(IReadOnlyCollection<LinkTarget> ended, IReadOnlyCollection<LinkTarget> back, CancellationToken cancellationToken) => UseAsync(
        (_, audit) =>
        {
            if (ended.Count > 0)
            {
                Record(audit, AuditLog.System, "Made inactive what is over or replaced", ended);
            }

            if (back.Count > 0)
            {
                Record(audit, AuditLog.System, "Made active again what is needed", back);
            }

            return Task.CompletedTask;
        },
        cancellationToken);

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

    public Task FinishRoundAsync(IReadOnlyList<LinkAnnouncement> links, IReadOnlyList<BuildAnnouncement> builds, IReadOnlyList<BuildTime> gone, IReadOnlyList<LinkEnd> over, DateTimeOffset at, CancellationToken cancellationToken) => UseAsync(
        async (x, audit) =>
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
            if (over.Count > 0)
            {
                audit.AddChange(AuditLog.System, "Reports are over, because nobody repeated them", string.Join(", ", over.Select(l => l.Place.Path).Distinct(StringComparer.Ordinal)), string.Join('\n', over.Select(l => $"{l.Place.Path}: {l.Link.Target.Path}").Order(StringComparer.Ordinal)), after: null);
            }

            await FinishAsync(x, at.ToUniversalTime(), cancellationToken).ConfigureAwait(false);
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

    private static BuildTime Read(StoredBuild build) => new(new LinkTarget(build.Kind, build.Name, build.Version), build.EndsAt, build.RenewedAt, build.RenewedBy, build.AnnouncedAt) { RetiredAt = build.RetiredAt, RetiredBy = build.RetiredBy, RetiredLines = build.RetiredLines?.Split('\n') ?? [], RetiredImport = build.RetiredImport };

    // Like the keys of KeepBuildsAsync
    private static IEnumerable<LinkTarget> Sort(IEnumerable<LinkTarget> builds) =>
        builds.DistinctBy(x => x.Key).OrderBy(x => x.Kind).ThenBy(x => x.Key.Key.Name, StringComparer.Ordinal).ThenBy(x => x.Version, StringComparer.Ordinal);

    private static void Record(AuditLog audit, string who, string action, IReadOnlyCollection<LinkTarget> builds)
    {
        List<string> paths = [.. builds.Select(x => x.Path).Order(StringComparer.Ordinal)];
        audit.AddChange(who, action, string.Join(", ", paths), before: null, string.Join('\n', paths));
    }

    private static Task<int> FinishAsync(VardhallDbContext database, DateTimeOffset now, CancellationToken cancellationToken) =>
        database.Expiry.ExecuteUpdateAsync(x => x.SetProperty(p => p.LastRoundAt, now), cancellationToken);

    private List<StoredBuild> Create(IReadOnlyCollection<LinkTarget> builds, DateTimeOffset endsAt, string who) =>
        [.. builds.DistinctBy(x => x.Key).Select(x => new StoredBuild { Kind = x.Kind, Key = x.Key.Key.Name, Version = x.Version ?? "", Name = x.Name, EndsAt = endsAt.ToUniversalTime(), RenewedAt = clock.GetUtcNow().ToUniversalTime(), RenewedBy = who })];

    private List<StoredBuild> Create(IReadOnlyCollection<Retirement> builds, DateTimeOffset endsAt, string who)
    {
        var known = builds.ToDictionary(x => (x.Build.Kind, x.Build.Key.Key.Name, x.Build.Version ?? ""));
        var rows = Create([.. builds.Select(x => x.Build)], endsAt, who);
        foreach (var row in rows)
        {
            var (_, lines, lastImport) = known[(row.Kind, row.Key, row.Version)];
            (row.RetiredLines, row.RetiredImport) = (lines.Count == 0 ? null : string.Join('\n', lines), lastImport?.ToUniversalTime());
        }

        return rows;
    }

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
