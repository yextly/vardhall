using Yextly.Vardhall.Collector.Hub;

namespace Yextly.Vardhall.Collector.Environments;

/// <summary>Decides which container builds are in use, and where. It changes nothing by itself.</summary>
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
    /// <param name="environments">What the organization supplied.</param>
    /// <param name="removed">Environments that a person confirmed as gone.</param>
    /// <param name="now">The current time.</param>
    /// <param name="maximumAge">An older file is not trusted.</param>
    public static UsagePlan Create(IReadOnlyList<HubProject> projects, IReadOnlyList<EnvironmentSbom> environments, IReadOnlyList<string> removed, DateTimeOffset now, TimeSpan maximumAge)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(environments);
        ArgumentNullException.ThrowIfNull(removed);

        // Other projects, such as the applications inside a container, are never touched
        var containers = projects.Where(x => x.IsContainer).ToList();
        var tagged = containers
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

        foreach (var tag in tagged.Select(x => x.Key).Where(x => !supplied.ContainsKey(x) && !gone.Contains(x)))
        {
            problems.Add($"{GetName(tag)}: no file. It stays as it is until it is removed on purpose.");
            usage[tag] = [.. tagged[tag]];
        }

        var byReference = containers.ToLookup(x => GetKey(x.Name, x.Version), x => x.Uuid);
        foreach (var (tag, environment) in supplied)
        {
            HashSet<Guid> used = [.. environment.Containers.SelectMany(x => byReference[GetKey(x.Name, x.Version)])];
            // Without the builds that have the tag only because the cluster shares them
            var own = tagged[tag].Except(environment.Cluster == null ? [] : tagged[GetTag(environment.Cluster)]);
            var problem = FindProblem(environment, now, maximumAge)
                ?? ((used.Count == 0) && own.Any() ? "none of its containers is in the hub any more. Its builds stay in use." : null);

            if (problem != null)
            {
                problems.Add($"{environment.Name}: {problem}");
                used.UnionWith(tagged[tag]);
            }

            usage[tag] = used;
        }

        var wanted = usage.SelectMany(x => x.Value.Select(p => (Project: p, Tag: x.Key))).ToList();

        var unknown = environments
            .SelectMany(x => x.Containers)
            .Distinct()
            .Where(x => !byReference.Contains(GetKey(x.Name, x.Version)))
            .OrderBy(x => x.ToString(), StringComparer.Ordinal)
            .ToList();

        // Probably the same container under another name. Its build would look unused
        var byShortName = containers.ToLookup(x => GetKey(GetShortName(x.Name), x.Version));
        foreach (var container in unknown)
        {
            if (byShortName[GetKey(GetShortName(container.Name), container.Version)].FirstOrDefault() is { } similar)
            {
                problems.Add($"{container}: not in the hub, but {similar} is. If they are the same container, use the same name. If not, upload the SBOM of the first.");
            }
        }

        // A failed upload takes the mark of the latest build with it. The build that had it would look unused
        var names = containers.Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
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

        var newest = VersionLines.FindNewest(containers);
        var tags = wanted.ToLookup(x => x.Project, x => x.Tag);

        return new UsagePlan
        {
            Changes = [.. containers
                .Select(x => FindChange(x, tags[x.Uuid], newest.Contains(x.Uuid), canDeactivate: problems.Count == 0))
                .OfType<ProjectChange>()
                .OrderByDescending(x => x.IsActive)
                .ThenBy(x => x.Project.ToString(), StringComparer.Ordinal)],
            Problems = problems,
            AlreadyRemoved = [.. gone.Where(x => !tagged.Contains(x)).Select(GetName)],
            Unknown = unknown,
        };
    }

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

    private static ProjectChange? FindChange(HubProject project, IEnumerable<string> tags, bool isNewestOfLine, bool canDeactivate)
    {
        var wanted = tags.ToHashSet(StringComparer.Ordinal);
        var current = project.Tags.Where(IsEnvironmentTag).Select(Normalize).ToHashSet(StringComparer.Ordinal);
        var isNewest = isNewestOfLine || (project.IsLatest && !VersionLines.IsMarkedForPruning(project));
        var isActive = (wanted.Count > 0) || isNewest || (project.IsActive && !canDeactivate);

        return (isActive == project.IsActive) && wanted.SetEquals(current)
            ? null
            : new ProjectChange { Project = project, Tags = wanted, IsActive = isActive };
    }

    // A registry does not distinguish upper and lower case in a name, but it does in a tag
    private static (string Name, string? Version) GetKey(string name, string? version) => (name.ToUpperInvariant(), version);

    private static string GetShortName(string name) => name[(name.LastIndexOf('/') + 1)..];

    private static string GetTag(string environment) => Normalize(TagPrefix + environment);

    private static string GetName(string tag) => tag[TagPrefix.Length..];

    // Dependency-Track can change the case of a tag
#pragma warning disable CA1308
    private static string Normalize(string tag) => tag.Trim().ToLowerInvariant();
#pragma warning restore CA1308
}
