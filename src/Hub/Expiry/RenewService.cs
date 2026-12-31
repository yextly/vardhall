using Yextly.Vardhall.Collector;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Views;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Expiry;

/// <summary>Starts the time of builds and links again. What is inside of them is held by them, so nothing is copied to it.</summary>
internal sealed class RenewService(HubReader reader, IPlaceStore places, IExpiryStore store, LinkWorker worker, LimitCache limits, TimeProvider clock)
{
    /// <exception cref="CollectionException">Something is wrong, so nothing was changed.</exception>
    public async Task<RenewResult> RenewAsync(RenewRequest request, string who, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var paths = request.Read();
        // Before the change, so that nothing is saved when the builds cannot be read
        var snapshot = await reader.ReadCurrentBuildsAsync(cancellationToken).ConfigureAwait(false);
        var (current, now) = (await limits.GetAsync(cancellationToken).ConfigureAwait(false), clock.GetUtcNow());
        var end = now + (request.Days is { } days ? TimeSpan.FromDays(days) : current.Expiry);

        var choice = new Choice(snapshot);
        foreach (var path in paths)
        {
            choice.Add(path);
        }

        var hasBuilds = snapshot.Projects.Count > 0;
        if (request.IsDryRun)
        {
            await places.CheckTakeOverAsync(hasBuilds, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await places.TakeOverAsync(snapshot.Usage.Places, hasBuilds, cancellationToken).ConfigureAwait(false);
            await places.NameDevicesAsync(snapshot.Usage.OldDevices, cancellationToken).ConfigureAwait(false);
            // A shorter time must not take the first one away, which every active build gets
            var record = snapshot.Expiry!.Record;
            await store.AddAsync([.. choice.Builds.Where(x => x.IsActive && (record.Find(x) == null)).Select(ExpiryRecord.CreateTarget)], now + current.Expiry, cancellationToken).ConfigureAwait(false);
            try
            {
                await store.RenewAsync([.. choice.Builds.Select(ExpiryRecord.CreateTarget)], [.. choice.Links.Select(x => (x.Place.Name, x.Link))], end, [.. choice.Builds.Where(x => !x.IsActive).Select(ExpiryRecord.CreateTarget)], who, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                // Also when nobody knows whether it was saved
                if (choice.Builds.Count > 0)
                {
                    worker.Signal();
                }
            }
        }

        // Nothing ends before the pages announced it
        var earliest = snapshot.Expiry!.Record.IsCounting ? now + current.ExpiryWarning : now;
        DateTimeOffset Longer(DateTimeOffset? known) => new[] { known ?? end, end, earliest }.Max();
        return new RenewResult
        {
            Renewed =
            [
                .. choice.Links.Select(x => new RenewedItem(x.Link.Target.Path, x.Place.Path, Longer(x.Link.EndsAt))),
                .. choice.Builds.Select(x => new RenewedItem(ExpiryRecord.CreateTarget(x).Path, null, Longer(snapshot.Expiry!.Record.Find(x)?.EndsAt ?? (x.IsActive ? now + current.Expiry : null)), snapshot.Expiry.Find(x) is { EndsAt: null, Doubt: null })),
            ],
            Skipped = choice.Skipped,
        };
    }

    /// <summary>What the paths name. Nothing changes here.</summary>
    private sealed class Choice(Snapshot snapshot)
    {
        private readonly ItemView _view = new(snapshot);
        private readonly HashSet<Guid> _seenBuilds = [];
        private readonly HashSet<(ItemKind Kind, string Name)> _seenPlaces = [];

        public List<HubProject> Builds { get; } = [];

        public List<(Place Place, PlaceLink Link)> Links { get; } = [];

        public List<SkippedItem> Skipped { get; } = [];

        public void Add(ItemPath path)
        {
            var (items, reason) = _view.Select(path);
            if (items.Count == 0)
            {
                throw new CollectionException(reason);
            }

            foreach (var (found, name, project) in items)
            {
                // A VM is a place and a build
                var isPlace = path.Kind is ItemKind.Environment or ItemKind.Cluster || ((path.Kind == ItemKind.Vm) && snapshot.Usage.Places.Any(x => (x.Kind == path.Kind) && (x.Name == EnvironmentTags.Normalize(name))));
                if (isPlace)
                {
                    AddPlace(path, found, name);
                }

                if (!isPlace || ((path.Kind == ItemKind.Vm) && (project != null) && ExpiryRecord.CanEnd(project)))
                {
                    AddBuild(path, found, project);
                }
            }
        }

        private void AddPlace(ItemPath path, string found, string name)
        {
            var normalized = EnvironmentTags.Normalize(name);
            if (!_seenPlaces.Add((path.Kind, normalized)))
            {
                return;
            }

            if (snapshot.Usage.Places.FirstOrDefault(x => (x.Kind == path.Kind) && (x.Name == normalized)) is not { Links.Count: > 0 } place)
            {
                Refuse(path, found, "Nobody reported what runs there, so there is nothing to renew. Use \"vardhall link\".");
                return;
            }

            foreach (var stored in place.Links)
            {
                var link = stored with { Target = snapshot.Usage.Resolve(place, stored.Target) };
                // The plan knows it by its stored name
                if (snapshot.Expiry!.Find(place.Name, stored.Target) is { State: EndState.Over } end)
                {
                    Skipped.Add(new(link.Target.Path, place.Path, $"Its time is over since {RenewCommand.FormatDay(end.EndsAt)}. When it still runs there, use \"vardhall link\". Otherwise use \"vardhall unlink\".", NeedsAttention: true));
                }
                else
                {
                    Links.Add((place, link));
                }
            }
        }

        private void AddBuild(ItemPath path, string found, HubProject? project)
        {
            if ((project != null) && project.IsVm && Snapshot.HasSbom(project) && !ExpiryRecord.CanEnd(project))
            {
                Refuse(path, found, "It is a device from before Vardhall knew VMs, and stays until the first SBOM of the VM. So there is nothing to renew.");
            }
            else if ((project == null) || !ExpiryRecord.CanEnd(project))
            {
                Refuse(path, found, "It has no SBOM in the hub, so there is nothing to renew. Upload it first.");
            }
            else if (_seenBuilds.Contains(project.Uuid))
            {
                // Named twice
            }
            else if (snapshot.IsRetired(project))
            {
                Refuse(path, found, $"It is retired. Take that back with \"vardhall retire --undo {ExpiryRecord.CreateTarget(project).Path}\".");
            }
            else if (path.IsFolder && (!project.IsActive || (snapshot.Expiry!.Find(project)?.State == EndState.Over)))
            {
                Skipped.Add(new(found, null, "It is inactive, or its time is over. Name its own path to bring it back.", NeedsAttention: false));
            }
            else
            {
                _seenBuilds.Add(project.Uuid);
                Builds.Add(project);
            }
        }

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
