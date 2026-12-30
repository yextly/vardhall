using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Collector.Environments;

/// <summary>Decides which containers, applications and bundles are in use, and where. It changes nothing by itself.</summary>
/// <remarks>An inactive build is not checked for new vulnerabilities. So every doubt keeps a build active.</remarks>
internal static class UsagePlanner
{
    public const string TagPrefix = "env:";

    public static bool IsEnvironmentTag(string tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        return tag.StartsWith(TagPrefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <param name="projects">Everything in the hub, inactive builds included.</param>
    /// <param name="bundles">The content of all bundles in the hub.</param>
    /// <param name="environments">What the organization supplied.</param>
    /// <param name="removed">Environments that a person confirmed as gone.</param>
    /// <param name="now">The current time.</param>
    /// <param name="maximumAge">An older file is not trusted.</param>
    /// <param name="deactivateApplications">Whether unused applications and bundles become inactive. An application can also run outside of the containers, and nothing here shows that.</param>
    /// <param name="remembered">What earlier runs found without an SBOM. One can have come since then.</param>
    /// <param name="findLastFile">The time of the last file of an environment that was trusted. An older one is not news.</param>
    /// <param name="contents">What the containers say about themselves.</param>
    public static UsagePlan Create(IReadOnlyList<HubProject> projects, IReadOnlyList<Bundle> bundles, IReadOnlyList<EnvironmentSbom> environments, IReadOnlyList<string> removed, DateTimeOffset now, TimeSpan maximumAge, bool deactivateApplications, IReadOnlyList<UncheckedContainer>? remembered = null, Func<string, DateTimeOffset?>? findLastFile = null, IReadOnlyList<ContainerContent>? contents = null)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(environments);
        ArgumentNullException.ThrowIfNull(removed);

        // Other projects, such as an application that no container or bundle names, are never touched
        var containers = projects.Where(x => x.IsContainer).ToList();
        var current = ContainerContent.FindCurrent(contents ?? [], projects, bundles, environments.SelectMany(x => x.Containers).Concat((remembered ?? []).Select(x => x.Container)));
        var links = new BundleLinks(projects, bundles, current);
        // Only a bundle names them, and the container says something else. An earlier run gave them tags
        var listedInBundles = bundles.SelectMany(x => x.Containers.Values).SelectMany(x => x).Select(x => BundleLinks.GetKey(x.Name, x.Version)).ToHashSet();
        var replaced = projects.Where(x => x.IsApplication && (x.LastImport != null) && !links.IsShipped(x) && listedInBundles.Contains(BundleLinks.GetKey(x.Name, x.Version))).ToList();
        bundles = links.Bundles;
        var tagged = containers.Concat(links.Applications).Concat(replaced)
            .SelectMany(x => x.Tags.Where(IsEnvironmentTag).Select(t => (Tag: Normalize(t), Project: x.Uuid)))
            .ToLookup(x => x.Tag, x => x.Project, StringComparer.Ordinal);
        var supplied = environments.ToDictionary(x => GetTag(x.Name), StringComparer.Ordinal);
        var gone = removed.Select(GetTag).ToHashSet(StringComparer.Ordinal);

        if (gone.FirstOrDefault(supplied.ContainsKey) is { } conflict)
        {
            throw new CollectionException($"The environment {GetName(conflict)} cannot be removed, because there is a file for it.");
        }

        var problems = new List<string>();
        var usage = new Dictionary<string, HashSet<Guid>>(StringComparer.Ordinal);
        var trusted = new HashSet<string>(StringComparer.Ordinal);
        // Where the hub shows after this run what the file says
        var shown = new HashSet<string>(StringComparer.Ordinal);

        var byReference = containers.ToLookup(x => BundleLinks.GetKey(x.Name, x.Version), x => x.Uuid);
        var rememberedBuilds = (remembered ?? []).ToLookup(x => GetTag(x.Environment), x => byReference[BundleLinks.GetKey(x.Container.Name, x.Container.Version)], StringComparer.Ordinal);
        foreach (var tag in tagged.Select(x => x.Key).Union(rememberedBuilds.Select(x => x.Key), StringComparer.Ordinal).Where(x => !supplied.ContainsKey(x) && !gone.Contains(x)))
        {
            problems.Add($"{GetName(tag)}: no file. It stays as it is until it is removed on purpose.");
            usage[tag] = [.. tagged[tag], .. rememberedBuilds[tag].SelectMany(x => x)];
        }

        var byId = containers.ToDictionary(x => x.Uuid);
        foreach (var (tag, environment) in supplied)
        {
            HashSet<Guid> used = [.. environment.Containers.SelectMany(x => byReference[BundleLinks.GetKey(x.Name, x.Version)])];
            // Without the builds that have the tag only because the cluster shares them
            var own = tagged[tag].Except(environment.Cluster == null ? [] : tagged[GetTag(environment.Cluster)]).ToList();
            var isLinked = environment.Containers.SelectMany(x => links.GetApplications(x.Name, x.Version)).SelectMany(links.GetProjects).Any();
            var fileProblem = FindProblem(environment, now, maximumAge) ?? FindOlder(environment, findLastFile?.Invoke(GetName(tag)));
            if (fileProblem == null)
            {
                trusted.Add(tag);
            }

            var problem = fileProblem
                ?? ((used.Count == 0) && own.Exists(x => !isLinked || byId.ContainsKey(x)) ? "none of its containers is in the hub any more. Its builds stay in use." : null);

            if (problem != null)
            {
                problems.Add($"{environment.Name}: {problem}");
                used.UnionWith(tagged[tag]);
            }
            else
            {
                shown.Add(tag);
            }

            usage[tag] = used;
        }

        // What an earlier run found can still run there, until a file that is trusted no longer lists it
        var known = trusted.Where(x => supplied[x].Cluster is not { } cluster || trusted.Contains(GetTag(cluster))).ToHashSet(StringComparer.Ordinal);
        foreach (var tag in supplied.Keys.Where(x => !known.Contains(x)))
        {
            usage[tag].UnionWith(rememberedBuilds[tag].SelectMany(x => x));
        }

        // An application is in use where a container that ships it is, even when the container itself has no SBOM
        foreach (var (tag, used) in usage)
        {
            var inUse = used.Where(byId.ContainsKey).Select(x => byId[x]).SelectMany(x => links.GetApplications(x.Name, x.Version))
                .Concat(supplied.TryGetValue(tag, out var environment) ? environment.Containers.SelectMany(x => links.GetApplications(x.Name, x.Version)) : []);
            used.UnionWith([.. inUse.SelectMany(links.GetProjects).Select(x => x.Uuid)]);

            // Without its bundle, a container can ship any of the applications found there before
            var shared = environment?.Cluster != null ? supplied.GetValueOrDefault(GetTag(environment.Cluster)) : null;
            if ((environment?.Containers ?? Enumerable.Empty<ContainerReference>()).Concat(shared?.Containers ?? Enumerable.Empty<ContainerReference>()).Any(links.IsLinkMissing))
            {
                used.UnionWith(tagged[tag].Where(x => !byId.ContainsKey(x)));
            }
        }

        var wanted = usage.SelectMany(x => x.Value.Select(p => (Project: p, Tag: x.Key))).ToList();

        var unknown = environments
            .SelectMany(x => x.Containers)
            .Distinct()
            .Where(x => !byReference.Contains(BundleLinks.GetKey(x.Name, x.Version)))
            .OrderBy(x => x.ToString(), StringComparer.Ordinal)
            .ToList();

        // What a cluster shares runs in each of its environments
        var unknownByEnvironment = supplied
            .SelectMany(x => x.Value.Containers
                .Concat(x.Value.Cluster is { } cluster && supplied.TryGetValue(GetTag(cluster), out var shared) ? shared.Containers : [])
                .Where(c => !byReference.Contains(BundleLinks.GetKey(c.Name, c.Version)))
                .DistinctBy(c => BundleLinks.GetKey(c.Name, c.Version))
                .Select(c => new UncheckedContainer(GetName(x.Key), c)))
            .ToList();
        var fullyKnown = known.Concat(gone).Select(GetName).ToList();

        // Probably the same container under another name. Its build would look unused
        var byShortName = containers.ToLookup(x => BundleLinks.GetKey(BundleLinks.GetShortName(x.Name), x.Version));
        foreach (var container in unknown)
        {
            if (byShortName[BundleLinks.GetKey(BundleLinks.GetShortName(container.Name), container.Version)].FirstOrDefault() is { } similar)
            {
                problems.Add($"{container}: not in the hub, but {similar} is. If they are the same container, use the same name. If not, upload the SBOM of the first.");
            }
        }

        // A failed upload takes the mark of the latest build with it. The build that had it would look unused
        var names = containers.Concat(links.Applications).Concat(bundles.Select(x => x.Project)).Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var project in projects.Where(x => !x.IsContainer && x.IsLatest && (x.LastImport == null) && names.Contains(x.Name)))
        {
            problems.Add($"{project}: it counts as the latest build, but has no SBOM. Upload it again.");
        }

        // What a cluster shares is in use in each of its environments
        foreach (var (tag, environment) in supplied.Where(x => x.Value.Cluster != null))
        {
            if (usage.TryGetValue(GetTag(environment.Cluster!), out var shared))
            {
                wanted.AddRange(shared.Select(x => (x, tag)));
            }
            else
            {
                problems.Add($"{environment.Name}: no file for its cluster {environment.Cluster}.");
            }
        }

        var listed = environments.SelectMany(x => x.Containers).Distinct().OrderBy(x => x.ToString(), StringComparer.Ordinal).ToList();
        var unknownApplications = listed
            .SelectMany(x => links.GetApplications(x.Name, x.Version).Where(a => !links.GetProjects(a).Any()).OrderBy(a => a.ToString(), StringComparer.Ordinal).Select(a => (Application: a, Container: x)))
            .ToList();

        // Probably the same application. The one in the hub would look unused
        var byText = projects.Where(x => x.IsApplication && (x.LastImport != null)).ToLookup(x => x.ToString(), StringComparer.OrdinalIgnoreCase);
        foreach (var application in unknownApplications.Select(x => x.Application).Distinct())
        {
            if (byText[application.ToString()].FirstOrDefault() is { } similar)
            {
                problems.Add($"{application}: not in the hub, but {similar} is. If they are the same application, use the same version.");
            }
        }

        // The newest containers count too, because they stay active and can ship an application that looks unused
        var newestContainers = FindNewest(containers);
        var unlinked = listed
            .Concat(containers.Where(x => newestContainers.Contains(x.Uuid)).Select(x => new ContainerReference { Name = x.Name, Version = x.Version ?? "" }))
            .Where(links.IsLinkMissing)
            .DistinctBy(x => BundleLinks.GetKey(x.Name, x.Version))
            .ToList();
        var empty = projects.Where(x => x.IsEmpty && x.IsActive).OrderBy(x => x.ToString(), StringComparer.Ordinal).ToList();

        return new UsagePlan
        {
            Changes =
            [
                .. FindChanges(containers, links, bundles, listed, wanted.ToLookup(x => x.Project, x => x.Tag), canDeactivate: problems.Count == 0, canDeactivateApplications: deactivateApplications && (problems.Count == 0) && (unlinked.Count == 0) && (empty.Count == 0)),
                // Where they run is not known any more, so they stay active
                .. replaced.Select(x => FindChange(x, wanted.Where(w => w.Project == x.Uuid).Select(w => w.Tag), isNeeded: false, canDeactivate: false)).OfType<ProjectChange>(),
                .. FindClusterChanges(projects, supplied, trusted, gone, canDeactivate: problems.Count == 0),
            ],
            Problems = problems,
            AlreadyRemoved = [.. gone.Where(x => !tagged.Contains(x)).Except(projects.Where(x => x.IsCluster).SelectMany(x => x.Tags).Where(IsEnvironmentTag).Select(Normalize), StringComparer.Ordinal).Select(GetName)],
            Unknown = unknown,
            UnknownByEnvironment = unknownByEnvironment,
            FullyKnown = fullyKnown,
            Files = trusted.ToDictionary(GetName, x => new TrustedFile(supplied[x].Timestamp, FindDataTime(x))),
            Gone = [.. gone.Select(GetName)],
            UnknownApplications = unknownApplications,
            Unlinked = unlinked,
            Empty = empty,
        };

        // What a cluster shares runs in the environment too, so the older of the two counts
        DateTimeOffset? FindDataTime(string tag)
        {
            var own = supplied[tag];
            var isShown = shown.Contains(tag);
            return own.Cluster == null ? isShown ? own.Timestamp : null
                : isShown && shown.Contains(GetTag(own.Cluster)) && supplied[GetTag(own.Cluster)].Timestamp is var shared ? own.Timestamp < shared ? own.Timestamp : shared
                : null;
        }
    }

    private static List<ProjectChange> FindChanges(List<HubProject> containers, BundleLinks links, IReadOnlyList<Bundle> bundles, List<ContainerReference> listed, ILookup<Guid, string> tags, bool canDeactivate, bool canDeactivateApplications)
    {
        // Each kind apart, because a bundle can have the name of an application
        var newestBundles = FindNewest([.. bundles.Select(x => x.Project)]);
        var newest = FindNewest(containers).Concat(FindNewest(links.Applications)).Concat(newestBundles).ToHashSet();

        // A bundle has no environment tag of its own, so its containers say whether it is in use
        var inUse = listed.Select(x => BundleLinks.GetKey(x.Name, x.Version))
            .Concat(containers.Where(x => tags[x.Uuid].Any()).Select(x => BundleLinks.GetKey(x.Name, x.Version)))
            .ToHashSet();

        // What the newest bundle delivers stays checked too, because it is delivered next
        var active = bundles
            .Where(x => newestBundles.Contains(x.Project.Uuid))
            .SelectMany(x => x.Containers.Keys)
            .Select(x => BundleLinks.GetKey(x.Name, x.Version))
            .Concat(inUse)
            .ToHashSet();
        bool IsKept(HubProject project) => tags[project.Uuid].Any() || newest.Contains(project.Uuid);
        bool IsNeeded(HubProject project, bool isDelivered) => IsKept(project) || (isDelivered && !VersionLines.IsMarkedForPruning(project));

        active.UnionWith([.. containers
            .Where(x => IsKept(x) || (x.IsActive && !canDeactivate))
            .Select(x => BundleLinks.GetKey(x.Name, x.Version))]);

        var activeApplications = active
            .SelectMany(x => links.GetApplications(x.Name, x.Version))
            .SelectMany(links.GetProjects)
            .Select(x => x.Uuid)
            .ToHashSet();

        var changes = containers.Select(x => FindChange(x, tags[x.Uuid], IsNeeded(x, active.Contains(BundleLinks.GetKey(x.Name, x.Version))), canDeactivate))
            .Concat(links.Applications.Select(x => FindChange(x, tags[x.Uuid], IsNeeded(x, activeApplications.Contains(x.Uuid)), canDeactivateApplications)))
            .Concat(bundles.Select(x => FindChange(x.Project, [], x.Containers.Keys.Any(c => inUse.Contains(BundleLinks.GetKey(c.Name, c.Version))) || IsNeeded(x.Project, x.Containers.Keys.Any(c => active.Contains(BundleLinks.GetKey(c.Name, c.Version)))), canDeactivateApplications)));

        return [.. changes
            .OfType<ProjectChange>()
            .OrderByDescending(x => x.IsActive)
            // A run that stops halfway must not take a tag away before the build that gets it has it
            .ThenByDescending(x => !x.Tags.IsSubsetOf(x.Project.Tags.Select(Normalize)))
            .ThenBy(x => x.Project.ToString(), StringComparer.Ordinal)];
    }

    /// <summary>A cluster is in use in its own environment, and in each one whose file names it. Only its latest SBOM counts, because it has one version at a time.</summary>
    private static IEnumerable<ProjectChange> FindClusterChanges(IReadOnlyList<HubProject> projects, Dictionary<string, EnvironmentSbom> supplied, HashSet<string> trusted, HashSet<string> gone, bool canDeactivate) =>
        projects
            .Where(x => x.IsCluster)
            .GroupBy(x => GetTag(x.Name), StringComparer.Ordinal)
            .Where(x => x.Any(p => p.IsLatest && (p.LastImport != null)))
            .SelectMany(versions =>
            {
                var tags = supplied
                    .Where(x => (x.Key == versions.Key) || ((x.Value.Cluster != null) && (GetTag(x.Value.Cluster) == versions.Key)))
                    .Select(x => x.Key)
                    // Without a file that is trusted, an environment stays as it is
                    .Concat(versions.SelectMany(x => x.Tags).Where(IsEnvironmentTag).Select(Normalize).Where(x => !trusted.Contains(x) && !gone.Contains(x)))
                    .ToHashSet(StringComparer.Ordinal);
                return versions.OrderByDescending(x => x.IsLatest).Select(x => FindChange(x, x.IsLatest ? tags : [], isNeeded: x.IsLatest, canDeactivate));
            })
            .OfType<ProjectChange>();

    private static HashSet<Guid> FindNewest(IReadOnlyList<HubProject> projects) =>
        [.. VersionLines.FindNewest(projects), .. projects.Where(x => x.IsLatest && !VersionLines.IsMarkedForPruning(x)).Select(x => x.Uuid)];

    /// <summary>With a problem, the builds listed are added, and none is taken away.</summary>
    private static string? FindProblem(EnvironmentSbom environment, DateTimeOffset now, TimeSpan maximumAge)
    {
        if (environment.Timestamp < now - maximumAge)
        {
            return $"the file is too old, from {environment.Timestamp.UtcDateTime:yyyy-MM-dd HH:mm} UTC. Its builds stay in use.";
        }

        // Such a file would never become too old. One hour allows for clocks that differ
        if (environment.Timestamp > now.AddHours(1))
        {
            return $"the file is from the future, {environment.Timestamp.UtcDateTime:yyyy-MM-dd HH:mm} UTC. Its builds stay in use.";
        }

        if (environment.Containers.Count == 0)
        {
            return "the file lists no container. Its builds stay in use.";
        }

        return environment.IsComplete ? null : "the file is incomplete. Its builds stay in use.";
    }

    // For example when somebody runs yesterday's job again. The same one again is fine
    private static string? FindOlder(EnvironmentSbom environment, DateTimeOffset? last) =>
        environment.Timestamp < last ? $"the file is older than the last one, from {environment.Timestamp.UtcDateTime:yyyy-MM-dd HH:mm} UTC. Its builds stay in use." : null;

    private static ProjectChange? FindChange(HubProject project, IEnumerable<string> tags, bool isNeeded, bool canDeactivate)
    {
        var wanted = tags.ToHashSet(StringComparer.Ordinal);
        var current = project.Tags.Where(IsEnvironmentTag).Select(Normalize).ToHashSet(StringComparer.Ordinal);
        var isActive = isNeeded || (project.IsActive && !canDeactivate);

        return (isActive == project.IsActive) && wanted.SetEquals(current)
            ? null
            : new ProjectChange { Project = project, Tags = wanted, IsActive = isActive };
    }

    private static string GetTag(string environment) => Normalize(TagPrefix + environment);

    private static string GetName(string tag) => tag[TagPrefix.Length..];

    // Dependency-Track can change the case of a tag
#pragma warning disable CA1308
    private static string Normalize(string tag) => tag.Trim().ToLowerInvariant();
#pragma warning restore CA1308
}
