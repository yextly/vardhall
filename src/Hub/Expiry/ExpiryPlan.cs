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
    private readonly Dictionary<(string Place, (ItemKind Kind, (string Name, string? Version) Key) Target), LinkEnd> _links = [];

    private ExpiryPlan(ExpiryRecord record)
    {
        Record = record;
    }

    public ExpiryRecord Record { get; }

    /// <summary>Those that are active, or have a time.</summary>
    public IReadOnlyCollection<BuildEnd> Builds => _builds.Values;

    public IReadOnlyCollection<LinkEnd> Links => _links.Values;

    /// <summary>Null when it never had a time, and for a cluster.</summary>
    public BuildEnd? Find(HubProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return _builds.GetValueOrDefault(project.Uuid);
    }

    /// <param name="place">The name of the environment or cluster, in small letters.</param>
    /// <param name="target">What runs there.</param>
    public LinkEnd? Find(string place, LinkTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return _links.GetValueOrDefault((place, target.Key));
    }

    public static ExpiryPlan Create(Snapshot snapshot, ExpiryRecord record, InstanceLimits limits, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(limits);

        var plan = new ExpiryPlan(record);
        new Calculation(plan, snapshot, limits, now).Run();
        return plan;
    }

    private sealed class Calculation(ExpiryPlan plan, Snapshot snapshot, InstanceLimits limits, DateTimeOffset now)
    {
        private readonly Dictionary<Guid, DateTimeOffset> _ends = [];
        private readonly Dictionary<(string Name, string? Version), ContainerReference> _held = [];
        // Bundles that say what is inside of a container that runs. They stay for that, and nothing else in them does
        private readonly Dictionary<Guid, DateTimeOffset> _describing = [];
        private readonly ILookup<(string Name, string? Version), HubProject> _bundles = snapshot.Bundles
            .SelectMany(x => x.Containers.Keys.Select(c => (Key: BundleLinks.GetKey(c.Name, c.Version), x.Project)))
            .ToLookup(x => x.Key, x => x.Project);
        private readonly HashSet<Guid> _kept = FindKept(snapshot);
        private readonly HashSet<string> _withoutLatest = snapshot.Projects.Where(x => x.IsLatest && !Snapshot.HasSbom(x)).Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Two names that differ only in their case share one time
        private static HashSet<Guid> FindKept(Snapshot snapshot)
        {
            var kept = ActivityPlanner.FindKept(snapshot);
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

            foreach (var project in snapshot.Projects.Where(ExpiryRecord.CanEnd))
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
            var doubt = unknown == null ? null : $"Nothing says which applications are inside of {LinkTarget.Create(unknown).Path}, so it could be any of them.";
            foreach (var project in snapshot.Projects.Where(x => x.IsApplication && ExpiryRecord.CanEnd(x)))
            {
                Close(project, doubt);
            }
        }

        private void Follow(Place place, PlaceLink link)
        {
            var end = GetEnd(link.EndsAt, link.AnnouncedAt);
            plan._links[(place.Name, link.Target.Key)] = new LinkEnd(place, link, end, GetState(link.EndsAt, end));
            // What a cluster shares counts there, with its own links
            if (link.Target.Kind == ItemKind.Cluster)
            {
                return;
            }

            var content = snapshot.Usage.Follow(place with { Kind = ItemKind.Environment, Links = [link] });
            var held = GetHeldUntil(link.EndsAt, link.AnnouncedAt);
            Raise(content.Builds.Select(snapshot.Find).OfType<HubProject>(), held);
            foreach (var container in content.Containers.Values)
            {
                Hold(container, end);
                Raise(_describing, _bundles[BundleLinks.GetKey(container.Name, container.Version)], held);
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
            // Without an end, it is inactive, and nobody ever asked for it
            var holds = _ends.TryGetValue(project.Uuid, out var last) ? Close(project, last, doubt) : DateTimeOffset.MinValue;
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
