using System.Globalization;
using Yextly.Vardhall.Collector;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Expiry;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Links;

/// <summary>Records what runs in an environment, in a cluster or on a VM. It answers when that is saved, and <see cref="LinkWorker"/> tells Dependency-Track later.</summary>
internal sealed class LinkService(HubReader reader, IPlaceStore store, IExpiryStore times, LinkWorker worker, LimitCache limits, TimeProvider clock)
{
    /// <param name="request">What the command sent.</param>
    /// <param name="isLinking">False when it does not run there any more.</param>
    /// <param name="who">For who looks later.</param>
    /// <param name="cancellationToken">Stops it before anything changed.</param>
    /// <exception cref="CollectionException">Something in it is wrong, so nothing changed.</exception>
    public async Task<LinkResult> ChangeAsync(LinkRequest request, bool isLinking, string who, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var (place, paths) = request.Read();
        if (!isLinking && (request.File != null))
        {
            throw new CollectionException("A file can only say what runs there.");
        }

        if (!isLinking && (request.Days != null))
        {
            throw new CollectionException("The days only say how long something counts that runs there.");
        }

        List<LinkTarget> targets = request.File is { } file
            ? [.. file.Containers.Select(LinkTarget.Create), .. string.IsNullOrWhiteSpace(file.Cluster) ? Enumerable.Empty<LinkTarget>() : [new LinkTarget(ItemKind.Cluster, file.Cluster.Trim(), null)]]
            : [.. paths.Select(x => new LinkTarget(x.Kind, x.Name, x.Version))];
        if (isLinking && (targets.Where(x => x.Kind is ItemKind.Bundle or ItemKind.Cluster).DistinctBy(x => x.Key).GroupBy(x => x.Kind == ItemKind.Bundle ? x.Key.Key.Name : "").FirstOrDefault(x => x.Count() > 1) is { } twice))
        {
            throw new CollectionException($"{string.Join(" and ", twice.Select(x => x.Path))} cannot both run there. An environment has one version of a bundle, and one cluster.");
        }

        var name = EnvironmentTags.Normalize(place.Name);
        var cluster = targets.Find(x => x.Kind == ItemKind.Cluster) is { } on ? EnvironmentTags.Normalize(on.Name) : null;
        var now = clock.GetUtcNow();
        var current = await limits.GetAsync(cancellationToken).ConfigureAwait(false);
        var duration = request.Days is { } days ? TimeSpan.FromDays(days) : current.Expiry;
        var vms = targets.Where(x => x.Kind == ItemKind.Vm).Select(x => EnvironmentTags.Normalize(x.Name)).ToList();

        // Before the change, so that nothing is saved when the builds cannot be read
        var snapshot = await reader.ReadCurrentBuildsAsync(cancellationToken).ConfigureAwait(false);
        // An earlier version knew a device as an application, and a pipeline can still name it like that
        var nothing = new Place { Kind = place.Kind, Name = name, IsKindKnown = true, Links = [] };
        List<LinkTarget> Resolve(Place? old) => [.. targets.Select(x => snapshot.Usage.Resolve(old ?? nothing, x))];
        PlaceChange Change(Place? old) => isLinking ? PlaceEditor.Link(old, place.Kind, name, Resolve(old), request.File, duration, now, who) : PlaceEditor.Unlink(old, Resolve(old));
        if (isLinking)
        {
            PlaceNames.Check(snapshot, place.Kind, name);
            if (cluster != null)
            {
                PlaceNames.Check(snapshot, ItemKind.Cluster, cluster);
            }

            PlaceNames.Check(snapshot, ItemKind.Vm, vms);
        }

        // Whoever says that it runs wants to have it checked
        var resolved = Resolve(snapshot.Usage.Places.FirstOrDefault(x => (x.Kind == place.Kind) && (x.Name == name)));
        List<LinkTarget> running = isLinking ? [.. targets.Concat(resolved).Distinct(), .. place.Kind is ItemKind.Cluster or ItemKind.Vm ? new[] { new LinkTarget(place.Kind, place.Name, null) } : []] : [];
        // The retirement and the call can have different names for an old device
        running.AddRange(snapshot.Projects.Where(x => x.IsVm && snapshot.IsRetired(x) && running.Exists(r => r.IsFor(ExpiryRecord.CreateTarget(x)))).Select(x => snapshot.Expiry!.Record.GetStored(x)).ToList());
        PlaceChange change;
        if (request.IsDryRun)
        {
            await store.CheckTakeOverAsync(snapshot.Projects.Count > 0, cancellationToken).ConfigureAwait(false);
            var copy = new MemoryPlaceStore();
            await copy.TakeOverAsync(snapshot.Usage.Places, snapshot.Projects.Count > 0, cancellationToken).ConfigureAwait(false);
            await copy.NameDevicesAsync(snapshot.Usage.OldDevices, cancellationToken).ConfigureAwait(false);
            change = await copy.ChangeAsync(place.Kind, name, isLinking ? cluster : null, Change, running, who, cancellationToken).ConfigureAwait(false);
            change = change with { Back = [.. snapshot.Projects.Where(snapshot.IsRetired).Select(snapshot.Expiry!.Record.GetStored).Where(x => running.Exists(r => r.IsFor(x)))] };
        }
        else
        {
            await store.TakeOverAsync(snapshot.Usage.Places, snapshot.Projects.Count > 0, cancellationToken).ConfigureAwait(false);
            await store.NameDevicesAsync(snapshot.Usage.OldDevices, cancellationToken).ConfigureAwait(false);
            await times.TakeOverRetirementsAsync(RetireService.FindMarked(snapshot), now + current.ExpiryWarning, cancellationToken).ConfigureAwait(false);
            try
            {
                change = await store.ChangeAsync(place.Kind, name, isLinking ? cluster : null, Change, running, who, cancellationToken).ConfigureAwait(false);
            }
            catch (UnknownOutcomeException)
            {
                // When it was saved, the same call later changes nothing, and would not tell the worker
                worker.Signal();
                throw;
            }

            // What was over there counts again, although nothing is new
            var wasOver = isLinking && (snapshot.Expiry?.Links.Any(x => (x.Place.Kind == place.Kind) && (x.Place.Name == name) && (x.State == EndState.Over)) == true);
            if (wasOver || (change.Added.Count + change.Removed.Count + change.Back.Count > 0))
            {
                worker.Signal();
            }
        }

        return Describe(snapshot, change, request.File, isLinking, current.Expiry) with
        {
            Back = GetPaths(change.Back),
            Renamed = !isLinking ? [] : [.. targets.Zip(resolved, (from, to) => (From: from, To: to)).Where(x => x.To.Kind != x.From.Kind).Select(x => new RenamedItem(x.From.Path, x.To.Path)).Distinct()],
        };
    }

    private static LinkResult Describe(Snapshot snapshot, PlaceChange change, EnvironmentSbom? file, bool isLinking, TimeSpan oldest)
    {
        // What the cluster shares, or runs on a VM, is said when that is linked
        var content = change.Place == null ? new PlaceContent() : snapshot.Usage.FollowOwn(change.Place);
        var missing = content.Containers.Values
            .SelectMany(x => snapshot.Links.GetApplications(x.Name, x.Version))
            .Where(x => !snapshot.Links.GetProjects(x).Any())
            .Select(x => new LinkTarget(ItemKind.Application, x.Name, x.Version));
        var clusters = (change.Place?.Links ?? []).Select(x => x.Target).Where(x => x.Kind == ItemKind.Cluster).ToList();
        var withSbom = snapshot.Projects.Where(x => x.IsCluster && Snapshot.HasSbom(x)).Select(x => EnvironmentTags.Normalize(x.Name)).ToHashSet(StringComparer.Ordinal);
        var reported = snapshot.Usage.Places.Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
        var notChecked = content.Unchecked.Values.Concat(missing).Concat(clusters.Where(x => !withSbom.Contains(EnvironmentTags.Normalize(x.Name)))).DistinctBy(x => x.Key).OrderBy(x => x.Path, StringComparer.Ordinal).ToList();

        return new LinkResult
        {
            Added = GetPaths(change.Added),
            Removed = GetPaths(change.Removed),
            Kept = GetPaths(change.Kept),
            NotLinked = GetPaths(change.NotLinked),
            NotChecked = GetPaths(notChecked),
            ApplicationsNotKnown = GetPaths(content.Containers.Values.Where(snapshot.Links.IsLinkMissing).Select(LinkTarget.Create)),
            // Taking something away has done all it was asked for
            Problems = !isLinking ? [] :
            [
                .. change.Newer.Select(x => $"{x.Path} was reported after the list was made, so it stays, although the list says something else."),
                .. clusters.Where(x => !reported.Contains(EnvironmentTags.Normalize(x.Name))).Select(x => $"Nobody reported what {x.Path} runs, so what it shares is missing here. Is the name right? If it is, use \"vardhall link {x.Path}\" with what runs there."),
                .. FindProblems(snapshot, notChecked, file, oldest),
            ],
        };
    }

    private static IEnumerable<string> FindProblems(Snapshot snapshot, List<LinkTarget> notChecked, EnvironmentSbom? file, TimeSpan oldest)
    {
        if (file?.IsComplete == false)
        {
            yield return "The file is incomplete, so nothing was taken away.";
        }

        if ((file != null) && (file.Timestamp < snapshot.ReadAt - oldest))
        {
            yield return $"The file is old, from {file.Timestamp.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.";
        }

        // Probably the same one under another name, and then it is not shown as in use
        var containers = snapshot.Projects.Where(x => x.IsContainer).ToLookup(x => BundleLinks.GetKey(BundleLinks.GetShortName(x.Name), x.Version));
        var applications = snapshot.Projects.Where(x => x.IsApplication && Snapshot.HasSbom(x)).ToLookup(x => x.ToString(), StringComparer.OrdinalIgnoreCase);
        foreach (var target in notChecked)
        {
            HubProject? similar = target.Kind switch
            {
                ItemKind.Container => containers[BundleLinks.GetKey(BundleLinks.GetShortName(target.Name), target.Version)].FirstOrDefault(),
                ItemKind.Application => applications[$"{target.Name}:{target.Version}"].FirstOrDefault(),
                _ => null,
            };
            if (similar != null)
            {
                yield return $"{target.Path} is not in the hub, but {ItemPath.Create(target.Kind, similar.Name, similar.Version)} is. If they are the same, use the same name and version. If not, upload the SBOM of the first.";
            }
        }
    }

    private static List<string> GetPaths(IEnumerable<LinkTarget> targets) => [.. targets.Select(x => x.Path).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
}
