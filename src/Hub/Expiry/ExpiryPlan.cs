using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Expiry;

/// <param name="Project">The build.</param>
/// <param name="Time">Its own time. Null when it has none yet.</param>
/// <param name="EndsAt">When nothing leads to it any more, and its own time is over. Null when it stays.</param>
/// <param name="State">How near that is.</param>
/// <param name="Doubt">Why it stays, although its time says something else. Null when there is no doubt.</param>
internal sealed record BuildEnd(HubProject Project, BuildTime? Time, DateTimeOffset? EndsAt, EndState State, string? Doubt = null);

/// <param name="Place">Where it runs.</param>
/// <param name="Link">What runs there.</param>
/// <param name="EndsAt">When it does not count any more, unless somebody reports it again.</param>
/// <param name="State">How near that is.</param>
internal sealed record LinkEnd(Place Place, PlaceLink Link, DateTimeOffset EndsAt, EndState State);

/// <summary>Calculates when each link and each build ends. The pages, the commands and the worker all use it, so they cannot disagree.</summary>
/// <remarks>Nothing copies a time to the content of something. A build ends when the last thing that leads to it does, so shared content survives.</remarks>
internal sealed class ExpiryPlan
{
    private readonly Dictionary<Guid, BuildEnd> _builds = [];
    private readonly Dictionary<Guid, HashSet<string>> _running = [];
    private readonly Dictionary<(string Name, string? Version), HashSet<string>> _undescribed = [];
    private readonly HashSet<Guid> _describing = [];
    private readonly HashSet<Guid> _waiting = [];
    private readonly Dictionary<(string Place, (ItemKind Kind, (string Name, string? Version) Key) Target), LinkEnd> _links = [];
    // The links to old devices, by the VM that they lead to
    private readonly Dictionary<(string Place, (ItemKind Kind, (string Name, string? Version) Key) Target), LinkEnd> _renamed = [];

    private ExpiryPlan(ExpiryRecord record, DateTimeOffset at)
    {
        (Record, At) = (record, at);
    }

    public ExpiryRecord Record { get; }

    /// <summary>Those that are active, or have a time.</summary>
    public IReadOnlyCollection<BuildEnd> Builds => _builds.Values;

    public IReadOnlyCollection<LinkEnd> Links => _links.Values;

    /// <summary>What the environments, clusters and VMs run, and the bundles that say what is inside of it or of a container that somebody renewed. A report that is over does not count when the expiry is on.</summary>
    public IEnumerable<Guid> Running => _running.Keys.Concat(_describing);

    /// <summary>The containers that run and do not say themselves what is inside, with the paths of the places. Only a bundle says it.</summary>
    public IReadOnlyDictionary<(string Name, string? Version), HashSet<string>> Undescribed => _undescribed;

    /// <summary>A container that counts, and nothing says which applications are inside. Null when there is none.</summary>
    public ContainerReference? Unknown { get; private set; }

    /// <summary>The paths of the environments, clusters and VMs that run a build.</summary>
    public IReadOnlyCollection<string> GetPlaces(HubProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return _running.GetValueOrDefault(project.Uuid) ?? [];
    }

    /// <summary>The time that it was calculated for.</summary>
    public DateTimeOffset At { get; }

    /// <summary>Whether an earlier version marked it with a tag, and the pages did not say yet for long enough that it becomes inactive.</summary>
    public bool IsWaitingToEnd(HubProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return !Record.HasRetirements || _waiting.Contains(project.Uuid);
    }

    /// <summary>Null when it never had a time, and for a cluster.</summary>
    public BuildEnd? Find(HubProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return _builds.GetValueOrDefault(project.Uuid);
    }

    /// <param name="place">The name of the environment, cluster or VM, in small letters.</param>
    /// <param name="target">What runs there.</param>
    public LinkEnd? Find(string place, LinkTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var (link, renamed) = (_links.GetValueOrDefault((place, target.Key)), _renamed.GetValueOrDefault((place, target.Key)));
        return (link == null) || (renamed?.EndsAt > link.EndsAt) ? renamed : link;
    }

    public static ExpiryPlan Create(Snapshot snapshot, ExpiryRecord record, InstanceLimits limits, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(limits);

        var plan = new ExpiryPlan(record, now);
        new Calculation(plan, snapshot, limits, now).Run();
        return plan;
    }

    private sealed class Calculation(ExpiryPlan plan, Snapshot snapshot, InstanceLimits limits, DateTimeOffset now)
    {
        private readonly Dictionary<Guid, DateTimeOffset> _ends = [];
        private readonly Dictionary<(string Name, string? Version), ContainerReference> _held = [];
        // Bundles that say what is inside of a container that runs. They stay for that, and nothing else in them does
        private readonly Dictionary<Guid, DateTimeOffset> _describing = [];
        private readonly Dictionary<(string Name, string? Version), (DateTimeOffset End, HashSet<string> Places)> _containers = [];
        private readonly ILookup<(string Name, string? Version), (HubProject Project, IReadOnlySet<ApplicationReference> Applications)> _bundles = snapshot.Bundles
            .SelectMany(x => x.Containers.Select(c => (Key: BundleLinks.GetKey(c.Key.Name, c.Key.Version), Value: (x.Project, c.Value))))
            .ToLookup(x => x.Key, x => x.Value);
        private readonly HashSet<(string Name, string? Version)> _known = snapshot.Contents.Select(x => BundleLinks.GetKey(x.Container.Name, x.Container.Version)).ToHashSet();
        private readonly HashSet<Guid> _kept = FindKept(snapshot, plan.Record);
        private readonly HashSet<(string Name, string? Version)> _renewed = [];
        private readonly HashSet<string> _withoutLatest = snapshot.Projects.Where(x => x.IsLatest && !Snapshot.HasSbom(x)).Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Two names that differ only in their case share one time
        private static HashSet<Guid> FindKept(Snapshot snapshot, ExpiryRecord record)
        {
            var kept = ActivityPlanner.FindKept(snapshot, record);
            var keys = snapshot.Projects.Where(x => kept.Contains(x.Uuid)).Select(x => ExpiryRecord.CreateTarget(x).Key).ToHashSet();
            return [.. snapshot.Projects.Where(x => keys.Contains(ExpiryRecord.CreateTarget(x).Key)).Select(x => x.Uuid)];
        }

        public void Run()
        {
            foreach (var place in snapshot.Usage.Places)
            {
                foreach (var link in place.Links)
                {
                    Follow(place, link);
                }
            }

            // The time of a retired one ended with it
            foreach (var project in snapshot.Projects.Where(x => ExpiryRecord.CanEnd(x) && !plan.Record.IsRetired(x)))
            {
                if (plan.Record.Find(project) is { } time)
                {
                    Raise([project], time.EndsAt);
                }
                else if (project.IsActive)
                {
                    // It gets its time in the next round
                    Raise([project], now + limits.Expiry);
                }
            }

            Describe();

            // From the top down, because each one holds what is inside
            foreach (var bundle in snapshot.Bundles.Where(x => ExpiryRecord.CanEnd(x.Project)))
            {
                var end = Close(bundle.Project, null);
                foreach (var container in bundle.Containers.Keys)
                {
                    Raise(snapshot.GetContainers(container), end);
                    // Also when the container itself has no SBOM
                    Raise(FindApplications(container.Name, container.Version), end);
                    Hold(container, _kept.Contains(bundle.Project.Uuid) ? DateTimeOffset.MaxValue : end);
                }
            }

            foreach (var project in snapshot.Projects.Where(x => x.IsContainer && ExpiryRecord.CanEnd(x)))
            {
                var end = Close(project, null);
                Raise(FindApplications(project.Name, project.Version), end);
                Hold(new ContainerReference { Name = project.Name, Version = project.Version ?? "" }, _kept.Contains(project.Uuid) ? DateTimeOffset.MaxValue : end);
            }

            var unknown = _held.Values.Where(snapshot.Links.IsLinkMissing).OrderBy(x => x.ToString(), StringComparer.Ordinal).FirstOrDefault();
            plan.Unknown = unknown;
            var doubt = unknown == null ? null : $"Nothing says which applications are inside of {LinkTarget.Create(unknown).Path}, so it could be any of them.";
            foreach (var project in snapshot.Projects.Where(x => x.IsApplication && ExpiryRecord.CanEnd(x)))
            {
                Close(project, doubt);
            }

            foreach (var project in snapshot.Projects.Where(x => x.IsVm && ExpiryRecord.CanEnd(x)))
            {
                Close(project, null);
            }

            foreach (var project in snapshot.Projects.Where(x => x.IsActive && plan.Record.IsRetiredByTag(x)))
            {
                Announce(project);
            }
        }

        // Nobody asked for the end now, so the pages say it for the whole time first. That starts when nothing needs it any more
        private void Announce(HubProject project)
        {
            var time = plan.Record.Find(project);
            var isNeeded = _kept.Contains(project.Uuid) || (_ends.GetValueOrDefault(project.Uuid) > now) || (project.IsCluster && snapshot.IsLinked(project));
            var end = (time?.AnnouncedAt ?? now) + limits.ExpiryWarning;
            var isOver = plan.Record.IsCounting && !isNeeded && (end <= now);
            if (!isOver)
            {
                plan._waiting.Add(project.Uuid);
            }

            if (plan.Record.IsCounting && (time?.RetiredAt != null))
            {
                plan._builds.TryAdd(project.Uuid, isNeeded ? new BuildEnd(project, time, null, EndState.Live) : new BuildEnd(project, time, end, isOver ? EndState.Over : EndState.Soon));
            }
        }

        private void Follow(Place place, PlaceLink link)
        {
            var end = GetEnd(link.EndsAt, link.AnnouncedAt);
            var linkEnd = new LinkEnd(place, link, end, GetState(link.EndsAt, end));
            plan._links[(place.Name, link.Target.Key)] = linkEnd;
            var target = snapshot.Usage.Resolve(place, link.Target) is { Kind: ItemKind.Vm } vm ? vm with { Version = null } : link.Target;
            if ((target.Key != link.Target.Key) && !(plan._renamed.GetValueOrDefault((place.Name, target.Key))?.EndsAt > end))
            {
                plan._renamed[(place.Name, target.Key)] = linkEnd;
            }

            // What a cluster shares counts there, with its own links
            if (link.Target.Kind == ItemKind.Cluster)
            {
                return;
            }

            // A VM is needed as long as something runs on it
            var content = snapshot.Usage.FollowOwn(place with { Kind = place.Kind == ItemKind.Vm ? place.Kind : ItemKind.Environment, Links = [link] });
            var held = GetHeldUntil(link.EndsAt, link.AnnouncedAt);
            // A report that is over holds nothing any more
            var counts = !plan.Record.IsOn || (end > now);
            Raise(content.Builds.Select(snapshot.Find).OfType<HubProject>(), held);
            if (counts)
            {
                foreach (var build in content.Builds)
                {
                    plan._running.TryAdd(build, new(StringComparer.Ordinal));
                    plan._running[build].Add(place.Path);
                }
            }

            foreach (var (key, container) in content.Containers)
            {
                Hold(container, end);
                var (known, places) = _containers.GetValueOrDefault(key);
                places ??= new(StringComparer.Ordinal);
                if (counts)
                {
                    places.Add(place.Path);
                }

                _containers[key] = (known > held ? known : held, places);
            }
        }

        // As few bundles as possible, because an old one often has the same container as the one that runs. Without any, nobody knows what is inside
        private void Describe()
        {
            DateTimeOffset GetOwnEnd(HubProject bundle) => _kept.Contains(bundle.Uuid) ? DateTimeOffset.MaxValue : _ends.GetValueOrDefault(bundle.Uuid);
            foreach (var project in snapshot.Projects.Where(x => x.IsContainer && ExpiryRecord.CanEnd(x) && !plan.Record.IsRetired(x)))
            {
                // One that nothing runs has a content too, as long as it counts by itself
                var key = BundleLinks.GetKey(project.Name, project.Version ?? "");
                var own = _kept.Contains(project.Uuid) ? DateTimeOffset.MaxValue : plan.Record.Find(project) is { } time ? GetHeldUntil(time.EndsAt, time.AnnouncedAt) : DateTimeOffset.MinValue;
                var (known, places) = _containers.GetValueOrDefault(key);
                _containers[key] = (known > own ? known : own, places ?? new(StringComparer.Ordinal));
                if ((plan.Record.Find(project)?.IsAskedFor == true) && (own > now))
                {
                    _renewed.Add(key);
                }
            }

            foreach (var (container, (end, places)) in _containers.Where(x => !_known.Contains(x.Key)))
            {
                if (places.Count > 0)
                {
                    plan._undescribed[container] = places;
                }

                var described = new HashSet<ApplicationReference>();
                var isDescribed = false;
                // A retired one stays only for what runs
                foreach (var (bundle, applications) in _bundles[container].Where(x => (places.Count > 0) || !plan.Record.IsRetired(x.Project)).OrderByDescending(x => _kept.Contains(x.Project.Uuid) || plan._running.ContainsKey(x.Project.Uuid)).ThenBy(x => plan.Record.IsRetired(x.Project)).ThenByDescending(x => GetOwnEnd(x.Project)).ThenByDescending(x => x.Project.LastImport).ThenBy(x => x.Project.Uuid))
                {
                    if (isDescribed && applications.IsSubsetOf(described))
                    {
                        continue;
                    }

                    isDescribed = true;
                    described.UnionWith(applications);
                    if (GetOwnEnd(bundle) < end)
                    {
                        Raise(_describing, [bundle], end);
                    }

                    if ((places.Count > 0) || _renewed.Contains(container))
                    {
                        plan._describing.Add(bundle.Uuid);
                    }
                }
            }
        }

        private void Hold(ContainerReference container, DateTimeOffset end)
        {
            if (end > now)
            {
                _held.TryAdd(BundleLinks.GetKey(container.Name, container.Version), container);
            }
        }

        private IEnumerable<HubProject> FindApplications(string container, string? version) => snapshot.Links.GetApplications(container, version).SelectMany(snapshot.Links.GetProjects);

        private void Raise(IEnumerable<HubProject> projects, DateTimeOffset end) => Raise(_ends, projects, end);

        private static void Raise(Dictionary<Guid, DateTimeOffset> ends, IEnumerable<HubProject> projects, DateTimeOffset end)
        {
            // What holds nothing says nothing about its content
            foreach (var project in end == DateTimeOffset.MinValue ? [] : projects)
            {
                if (!ends.TryGetValue(project.Uuid, out var known) || (known < end))
                {
                    ends[project.Uuid] = end;
                }
            }
        }

        /// <returns>Until when it holds what is inside.</returns>
        private DateTimeOffset Close(HubProject project, string? doubt)
        {
            // Without an end, it is inactive, and nobody ever asked for it. Only what runs keeps a retired one
            var last = !plan.Record.IsRetired(project) || plan._running.ContainsKey(project.Uuid) ? _ends.GetValueOrDefault(project.Uuid) : DateTimeOffset.MinValue;
            var holds = last == DateTimeOffset.MinValue ? last : Close(project, last, doubt);
            if (_describing.TryGetValue(project.Uuid, out var longer) && (longer > last))
            {
                Close(project, longer, doubt);
                // An announcement would be about the longer time, and the rest of the bundle does not have that one
                return holds == DateTimeOffset.MaxValue ? holds : last;
            }

            return holds;
        }

        private DateTimeOffset Close(HubProject project, DateTimeOffset last, string? doubt)
        {
            var time = plan.Record.Find(project);
            var end = GetEnd(last, time?.AnnouncedAt);
            var held = GetHeldUntil(last, time?.AnnouncedAt);
            var state = GetState(last, end);
            if (_kept.Contains(project.Uuid) || (last == DateTimeOffset.MaxValue))
            {
                plan._builds[project.Uuid] = new BuildEnd(project, time, null, EndState.Live);
                return held;
            }

            doubt = _withoutLatest.Contains(project.Name) ? $"The latest entry of {project.Name} has no SBOM. Upload it again." : doubt;
            if ((state != EndState.Live) && (doubt != null))
            {
                plan._builds[project.Uuid] = new BuildEnd(project, time, null, EndState.Live, doubt);
                return DateTimeOffset.MaxValue;
            }

            plan._builds[project.Uuid] = new BuildEnd(project, time, end, state);
            return held;
        }

        // Until when its content counts. Without an announcement, the end below moves with the clock, and the content would never end
        private DateTimeOffset GetHeldUntil(DateTimeOffset end, DateTimeOffset? announcedAt) => announcedAt == null ? end : GetEnd(end, announcedAt);

        // Not before the pages announced it for the whole time, whatever the reason for the delay was
        private DateTimeOffset GetEnd(DateTimeOffset end, DateTimeOffset? announcedAt)
        {
            if (!plan.Record.IsCounting || IsFar(end))
            {
                return end;
            }

            var earliest = (announcedAt ?? now) + limits.ExpiryWarning;
            return earliest > end ? earliest : end;
        }

        private EndState GetState(DateTimeOffset end, DateTimeOffset announcedEnd) =>
            !plan.Record.IsCounting || IsFar(end) ? EndState.Live : announcedEnd <= now ? EndState.Over : EndState.Soon;

        private bool IsFar(DateTimeOffset end) => end - now > limits.ExpiryWarning;
    }
}
