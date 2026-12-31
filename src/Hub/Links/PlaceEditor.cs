using System.Globalization;
using Yextly.Vardhall.Collector;
using Yextly.Vardhall.Collector.Environments;

namespace Yextly.Vardhall.Hub.Links;

/// <param name="Place">As it is after the change. Null when nothing is linked any more.</param>
/// <param name="Added">What did not run there before.</param>
/// <param name="Removed">What does not run there any more.</param>
/// <param name="Kept">What the call named, and what ran there already.</param>
/// <param name="NotLinked">What the call wanted to take away, and what did not run there.</param>
internal sealed record PlaceChange(Place? Place, IReadOnlyList<LinkTarget> Added, IReadOnlyList<LinkTarget> Removed, IReadOnlyList<LinkTarget> Kept, IReadOnlyList<LinkTarget> NotLinked)
{
    /// <summary>What a list would have taken away, but was reported after the list was made.</summary>
    public IReadOnlyList<LinkTarget> Newer { get; init; } = [];

    /// <summary>What was retired, and counts again because it runs here.</summary>
    public IReadOnlyList<LinkTarget> Back { get; init; } = [];
}

/// <summary>Calculates what a call changes in one place. It never says anything about another one.</summary>
internal static class PlaceEditor
{
    // Clocks can differ
    private static readonly TimeSpan _tolerance = TimeSpan.FromHours(1);

    /// <param name="old">Null when the hub does not know the place yet.</param>
    /// <param name="kind">Whether it is an environment, a cluster or a VM.</param>
    /// <param name="name">Its name in small letters.</param>
    /// <param name="targets">What runs there.</param>
    /// <param name="file">The list that this comes from. Null when each one was named.</param>
    /// <param name="duration">For how long it counts.</param>
    /// <param name="now">The current time.</param>
    /// <param name="who">For who looks later.</param>
    /// <exception cref="CollectionException">The list does not count.</exception>
    public static PlaceChange Link(Place? old, ItemKind kind, string name, IReadOnlyList<LinkTarget> targets, EnvironmentSbom? file, TimeSpan duration, DateTimeOffset now, string who)
    {
        ArgumentNullException.ThrowIfNull(targets);

        if (file != null)
        {
            Check(file, old?.LastFile, now);
        }

        var known = (old?.Links ?? []).ToDictionary(x => x.Target.Key);
        bool IsNewer(PlaceLink link) => (file != null) && ((link.DataFrom ?? link.RenewedAt) > file.Timestamp);
        var namesCluster = targets.Any(x => x.Kind == ItemKind.Cluster);
        // The environment moved after the list was made
        var hasNewerCluster = namesCluster && known.Values.Any(x => (x.Target.Kind == ItemKind.Cluster) && IsNewer(x) && !targets.Any(t => t.Key == x.Target.Key));
        var named = targets.Where(x => !hasNewerCluster || (x.Kind != ItemKind.Cluster)).DistinctBy(x => x.Key).ToList();
        var keys = named.Select(x => x.Key).ToHashSet();
        var bundles = named.Where(x => x.Kind == ItemKind.Bundle).Select(x => x.Key.Key.Name).ToHashSet(StringComparer.Ordinal);

        // A new version of a bundle replaces the old one, and an environment is on one cluster. Two versions of a container can run side by side, and an environment has many VMs
        bool IsReplaced(LinkTarget target) => !keys.Contains(target.Key) && (target.Kind switch
        {
            ItemKind.Bundle => bundles.Contains(target.Key.Key.Name),
            ItemKind.Cluster => namesCluster,
            ItemKind.Container => file?.IsComplete == true,
            _ => false,
        });

        var replaced = known.Values.Where(x => IsReplaced(x.Target)).ToLookup(IsNewer);
        var removed = replaced[false].ToList();
        var from = file?.Timestamp ?? now;
        // With a gap, the list does not say that nothing else runs there. So the place does not look newer than before
        var isIncomplete = file?.IsComplete == false;
        var links = named.Select(x => known.GetValueOrDefault(x.Key) is { } link
            ? link with { DataFrom = isIncomplete || (link.DataFrom > from) ? link.DataFrom : from, RenewedAt = now, RenewedBy = who, EndsAt = Max(link.EndsAt, now + duration), AnnouncedAt = null }
            : new PlaceLink { Target = x, DataFrom = isIncomplete && (old == null) ? null : from, RenewedAt = now, RenewedBy = who, EndsAt = now + duration });

        return new PlaceChange(
            new Place
            {
                Kind = kind,
                Name = name,
                IsKindKnown = true,
                LastFile = file?.Timestamp ?? old?.LastFile,
                Links = [.. known.Values.Where(x => !keys.Contains(x.Target.Key)).Except(removed), .. links],
            },
            [.. named.Where(x => !known.ContainsKey(x.Key))],
            [.. removed.Select(x => x.Target)],
            [.. named.Where(x => known.ContainsKey(x.Key))],
            []) { Newer = [.. replaced[true].Select(x => x.Target)] };
    }

    /// <summary>Changes the links to devices from before Vardhall knew VMs. Dependency-Track deletes a device later, and then nobody could tell that the link was about one.</summary>
    /// <param name="old">The place as it is now.</param>
    /// <param name="devices">Their names and versions, which no application has.</param>
    public static PlaceChange NameDevices(Place old, IReadOnlySet<(string Name, string? Version)> devices)
    {
        ArgumentNullException.ThrowIfNull(old);
        ArgumentNullException.ThrowIfNull(devices);

        // Nothing linked a VM to a VM
        var known = old.Links.ToLookup(x => (old.Kind != ItemKind.Vm) && (x.Target.Kind == ItemKind.Application) && devices.Contains(x.Target.Key.Key));
        var links = known[true].Select(x => x with { Target = LinkTarget.CreateDevice(x.Target) }).ToList();
        return new PlaceChange(
            old with { Links = [.. known[false].Concat(links).GroupBy(x => x.Target.Key).Select(x => x.MaxBy(l => l.EndsAt)!)] },
            [.. links.Select(x => x.Target)],
            [.. known[true].Select(x => x.Target)],
            [],
            []);
    }

    /// <summary>A place where nothing is linked any more is gone.</summary>
    public static PlaceChange Unlink(Place? old, IReadOnlyList<LinkTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);

        var keys = targets.Select(x => x.Key).ToHashSet();
        // Without a version, it is the VM with all its old devices
        var known = (old?.Links ?? []).ToLookup(x => keys.Contains(x.Target.Key) || targets.Any(t => (t.Kind == ItemKind.Vm) && (t.Version == null) && t.IsFor(x.Target)));
        var removed = known[true].Select(x => x.Target).ToList();
        var left = known[false].ToList();
        var removedKeys = removed.Select(x => x.Key).ToHashSet();
        return new PlaceChange(left.Count == 0 ? null : old! with { Links = left }, [], removed, [], [.. targets.DistinctBy(x => x.Key).Where(x => !removedKeys.Contains(x.Key) && !removed.Exists(x.IsFor))]);
    }

    private static void Check(EnvironmentSbom file, DateTimeOffset? last, DateTimeOffset now)
    {
        if (file.Containers.Count == 0)
        {
            throw new CollectionException("The file lists no container.");
        }

        // An old file would never look old after it
        if (file.Timestamp > now + _tolerance)
        {
            throw new CollectionException($"The file is from the future, {Describe(file.Timestamp)}.");
        }

        // For example when somebody runs yesterday's job again. The same one again is fine
        if (file.Timestamp < last)
        {
            throw new CollectionException($"The file is from {Describe(file.Timestamp)}, and the last one is newer, from {Describe(last.Value)}.");
        }
    }

    private static DateTimeOffset Max(DateTimeOffset first, DateTimeOffset second) => first > second ? first : second;

    private static string Describe(DateTimeOffset time) => $"{time.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC";
}
