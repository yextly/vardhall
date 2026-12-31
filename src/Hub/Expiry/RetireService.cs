using Yextly.Vardhall.Collector;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Views;

namespace Yextly.Vardhall.Hub.Expiry;

/// <summary>Ends builds, environments, clusters and VMs at once, in every mode of the expiry. <see cref="LinkWorker"/> tells Dependency-Track later.</summary>
internal sealed class RetireService(HubReader reader, IPlaceStore places, IExpiryStore store, LinkWorker worker, LimitCache limits, TimeProvider clock)
{
    // A message names some of them, because a folder can hold hundreds
    private const int MostNamed = 5;

    /// <summary>What an earlier version, or a person in Dependency-Track, marked with a tag. When two names differ only in their case, both need it, because they share one time.</summary>
    public static IReadOnlyList<Retirement> FindMarked(Snapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return Retirement.Create(snapshot.Projects.GroupBy(x => ExpiryRecord.CreateTarget(x).Key).Where(x => x.All(VersionLines.IsMarkedForPruning)).SelectMany(x => x));
    }

    /// <exception cref="CollectionException">Something is wrong or still held, so nothing was changed.</exception>
    public async Task<RetireResult> RetireAsync(RetireRequest request, string who, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var paths = request.Read();
        // Before the change, so that nothing is saved when the builds cannot be read
        var snapshot = await reader.ReadCurrentBuildsAsync(cancellationToken).ConfigureAwait(false);
        var choice = new Choice(snapshot, request);
        foreach (var path in paths)
        {
            choice.Add(path);
        }

        var needsRecursive = !request.IsUndo && !request.IsRecursive && paths.Any(x => x.IsFolder) && ((request.Line == null) || choice.HasManyNames);
        var refusals = request.IsUndo ? [] : choice.FindHeld();
        if ((refusals.Count > 0) && !needsRecursive)
        {
            throw new CollectionException($"{string.Join(" ", refusals.Take(MostNamed).Select(x => $"{x.Path} {x.Reason}."))}{(refusals.Count > MostNamed ? $" And {refusals.Count - MostNamed} more." : "")} Use \"vardhall unlink\" for what does not run any more.");
        }

        var hasBuilds = snapshot.Projects.Count > 0;
        if (request.IsDryRun || needsRecursive)
        {
            await places.CheckTakeOverAsync(hasBuilds, cancellationToken).ConfigureAwait(false);
        }
        else if (choice.Builds.Count + choice.Places.Count > 0)
        {
            await places.TakeOverAsync(snapshot.Usage.Places, hasBuilds, cancellationToken).ConfigureAwait(false);
            var current = await limits.GetAsync(cancellationToken).ConfigureAwait(false);
            await store.TakeOverRetirementsAsync(FindMarked(snapshot), clock.GetUtcNow() + current.ExpiryWarning, cancellationToken).ConfigureAwait(false);
            var builds = Retirement.Create(choice.Builds);
            try
            {
                await (request.IsUndo
                    ? store.TakeBackAsync([.. choice.Builds.Select(x => snapshot.Expiry!.Record.GetStored(x)).DistinctBy(x => x.Key)], clock.GetUtcNow() + current.Expiry, who, cancellationToken)
                    : store.RetireAsync(builds, choice.Places, who, cancellationToken)).ConfigureAwait(false);
            }
            finally
            {
                // Also when nobody knows whether it was saved
                worker.Signal();
            }
        }

        return new RetireResult
        {
            Changed = [.. choice.Places.Select(x => x.Path).Concat(choice.Builds.Select(x => ExpiryRecord.CreateTarget(x).Path)).Distinct(StringComparer.Ordinal).Except(refusals.Select(x => x.Path), StringComparer.Ordinal)],
            Skipped = [.. choice.Skipped, .. refusals.Select(x => new SkippedItem(x.Path, null, $"It {x.Reason}.", NeedsAttention: true))],
            Problems = !request.IsUndo && choice.Builds.Any(x => x.IsApplication) && (snapshot.Expiry?.Unknown is { } unknown)
                ? [$"Nothing says which applications are inside of {LinkTarget.Create(unknown).Path}. When one of these is, \"vardhall retire --undo\" brings it back."]
                : [],
            NeedsRecursive = needsRecursive,
        };
    }

    /// <summary>What the paths name. Nothing changes here.</summary>
    private sealed class Choice(Snapshot snapshot, RetireRequest request)
    {
        private readonly ItemView _view = new(snapshot);
        private readonly HashSet<Guid> _seen = [];
        private readonly ILookup<(ItemKind, (string, string?)), HubProject> _byKey = snapshot.Projects.ToLookup(x => ExpiryRecord.CreateTarget(x).Key);

        public List<HubProject> Builds { get; } = [];

        public List<Place> Places { get; } = [];

        public List<SkippedItem> Skipped { get; } = [];

        /// <summary>A line of one product is clear. One of several could be a mistake.</summary>
        public bool HasManyNames => Builds.Select(x => ExpiryRecord.CreateTarget(x).Key).Select(x => (x.Kind, x.Key.Name)).Distinct().Skip(1).Any();

        public void Add(ItemPath path)
        {
            var (items, reason) = _view.Select(path);
            if (!ItemPath.HasVersions(path.Kind))
            {
                if (items.Count == 0)
                {
                    // The same call a second time
                    Skipped.Add(new(path.ToString(), null, reason, NeedsAttention: false));
                }

                foreach (var (found, name, _) in items)
                {
                    AddPlace(path, found, name);
                }

                return;
            }

            if (items.Count == 0)
            {
                throw new CollectionException(reason);
            }

            var chosen = request.Line == null ? items : [.. items.Where(x => (x.Project != null) && VersionLines.GetLines(x.Project).Contains(request.Line.Trim()))];
            if (chosen.Count == 0)
            {
                throw new CollectionException($"No build in {path} has the version line {request.Line}.");
            }

            foreach (var (found, _, project) in chosen)
            {
                // The tag of an earlier version can be on one without an SBOM, and nothing else takes it away
                if ((project == null) || (!ExpiryRecord.CanEnd(project) && !(request.IsUndo && snapshot.IsRetired(project))))
                {
                    Refuse(path, found, "It has no SBOM in the hub, so nothing checks it.");
                }
                else
                {
                    // Two names that differ only in their case share one time, so both end
                    foreach (var same in _byKey[ExpiryRecord.CreateTarget(project).Key])
                    {
                        AddBuild(same.Uuid == project.Uuid ? found : ExpiryRecord.CreateTarget(same).Path, same);
                    }
                }
            }
        }

        /// <summary>What an environment or another build still needs, when all that was chosen is gone.</summary>
        public List<(string Path, string Reason)> FindHeld()
        {
            var places = Places.Select(x => x.Path).ToHashSet(StringComparer.Ordinal);
            var result = new List<(string, string)>();
            var held = new HashSet<Guid>();
            foreach (var cluster in Places.Where(x => x.Kind == ItemKind.Cluster).Select(x => x.Name).Concat(Builds.Where(x => x.IsCluster).Select(x => EnvironmentTags.Normalize(x.Name))).Distinct(StringComparer.Ordinal))
            {
                AddHeld(ItemPath.Create(ItemKind.Cluster, cluster).ToString(), "still has the environments", snapshot.Usage.Places.Where(x => x.Links.Any(l => (l.Target.Kind == ItemKind.Cluster) && (EnvironmentTags.Normalize(l.Target.Name) == cluster))).Select(x => x.Path).Where(x => !places.Contains(x)));
            }

            foreach (var vm in Places.Where(x => x.Kind == ItemKind.Vm).Select(x => x.Name).Concat(Builds.Where(x => x.IsVm).Select(x => EnvironmentTags.Normalize(x.Name))).Distinct(StringComparer.Ordinal))
            {
                AddHeld(ItemPath.Create(ItemKind.Vm, vm).ToString(), "is still in", snapshot.Usage.GetPlacesOfVm(vm).Select(x => x.Path).Where(x => !places.Contains(x)).Order(StringComparer.Ordinal));
            }

            // What runs stays in any case, so it can still hold something, or say what is inside of it
            foreach (var build in Builds.Where(x => !x.IsVm))
            {
                Check(build, (snapshot.Expiry?.GetPlaces(build) ?? []).Order(StringComparer.Ordinal).Concat(FindHolders(build, Builds.Select(x => x.Uuid).ToHashSet())));
            }

            int before;
            do
            {
                before = held.Count;
                var chosen = Builds.Select(x => x.Uuid).Except(held).ToHashSet();
                foreach (var build in Builds.Where(x => chosen.Contains(x.Uuid)))
                {
                    Check(build, FindHolders(build, chosen).Concat(build.IsBundle ? FindPlacesToKnow(build, chosen).Order(StringComparer.Ordinal) : []));
                }
            }
            while (held.Count > before);

            return result;

            void Check(HubProject build, IEnumerable<string> holders)
            {
                if (AddHeld(ExpiryRecord.CreateTarget(build).Path, "is still needed by", holders.Where(x => !places.Contains(x))))
                {
                    held.Add(build.Uuid);
                }
            }

            bool AddHeld(string path, string reason, IEnumerable<string> holders)
            {
                List<string> names = [.. holders.Distinct(StringComparer.Ordinal)];
                if (names.Count > 0)
                {
                    result.Add((path, $"{reason} {string.Join(", ", names.Take(MostNamed))}{(names.Count > MostNamed ? $" and {names.Count - MostNamed} more" : "")}"));
                }

                return names.Count > 0;
            }
        }

        // The bundles and containers with it inside. A cluster is in none
        private IEnumerable<string> FindHolders(HubProject build, HashSet<Guid> chosen) =>
            snapshot.GetBundles(build).Concat(build.IsApplication ? snapshot.GetContainers(build) : [])
                .Where(x => x.IsActive && !snapshot.IsRetired(x) && !chosen.Contains(x.Uuid))
                .Select(x => ExpiryRecord.CreateTarget(x).Path)
                .Order(StringComparer.Ordinal);

        // Where a container runs, and no other bundle says as much about its content
        private IEnumerable<string> FindPlacesToKnow(HubProject bundle, HashSet<Guid> chosen)
        {
            var others = snapshot.Bundles.Where(x => !snapshot.IsRetired(x.Project) && !chosen.Contains(x.Project.Uuid)).SelectMany(x => x.Containers).ToLookup(x => BundleLinks.GetKey(x.Key.Name, x.Key.Version), x => x.Value);
            foreach (var (container, applications) in snapshot.Bundles.Where(x => x.Project.Uuid == bundle.Uuid).SelectMany(x => x.Containers))
            {
                var key = BundleLinks.GetKey(container.Name, container.Version);
                if ((snapshot.Expiry?.Undescribed.GetValueOrDefault(key) is { } places) && (!others[key].Any() || !applications.IsSubsetOf(others[key].SelectMany(x => x))))
                {
                    foreach (var place in places)
                    {
                        yield return place;
                    }
                }
            }
        }

        private void AddPlace(ItemPath path, string found, string name)
        {
            var normalized = EnvironmentTags.Normalize(name);
            if (!request.IsUndo && (snapshot.Usage.Places.FirstOrDefault(x => (x.Name == normalized) && (x.Kind == path.Kind)) is { } place) && !Places.Contains(place))
            {
                Places.Add(place);
            }

            if (path.Kind == ItemKind.Environment)
            {
                return;
            }

            var versions = snapshot.Projects.Where(x => (x.Kind == path.Kind) && (EnvironmentTags.Normalize(x.Name) == normalized)).ToList();
            foreach (var version in versions.Where(x => IsToDo(x) && _seen.Add(x.Uuid)))
            {
                Builds.Add(version);
            }

            // Only another place names it, or an SBOM that is done already
            if (!Places.Exists(x => (x.Name == normalized) && (x.Kind == path.Kind)) && !Builds.Exists(versions.Contains))
            {
                if (!request.IsUndo && (path.Kind == ItemKind.Vm) && snapshot.Usage.GetPlacesOfVm(normalized).Any())
                {
                    Refuse(path, found, "It has no SBOM, and an environment or a cluster still has it. Use \"vardhall unlink\" there.");
                }
                else if (!request.IsUndo && snapshot.Usage.Places.Any(x => x.Links.Any(l => (l.Target.Kind == ItemKind.Cluster) && (EnvironmentTags.Normalize(l.Target.Name) == normalized))))
                {
                    Refuse(path, found, "Nobody reported what it runs, and an environment is still on it.");
                }
                else
                {
                    Skipped.Add(new(found, null, request.IsUndo ? "It is not retired." : "It is retired already.", NeedsAttention: false));
                }
            }
        }

        private void AddBuild(string found, HubProject project)
        {
            if (!_seen.Add(project.Uuid))
            {
                // Named twice
            }
            else if (IsToDo(project))
            {
                Builds.Add(project);
            }
            else
            {
                Skipped.Add(new(found, null, request.IsUndo ? "It is not retired." : "It is retired already.", NeedsAttention: false));
            }
        }

        // One that a tag retired can still be active for some days. Whoever retires it now does not want to wait
        private bool IsToDo(HubProject project) =>
            snapshot.IsRetired(project) ? request.IsUndo || (project.IsActive && (snapshot.Expiry?.Record.IsRetiredByTag(project) == true)) : !request.IsUndo;

        // One that was named has to work. In a folder, the others still count
        private void Refuse(ItemPath path, string found, string reason)
        {
            if (!path.IsFolder)
            {
                throw new CollectionException($"{found}: {reason}");
            }

            Skipped.Add(new(found, null, reason, NeedsAttention: false));
        }
    }
}
