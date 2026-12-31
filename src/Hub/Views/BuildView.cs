using Yextly.Vardhall.Collector.Clusters;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Views;

internal static class BuildView
{
    // More would only make the page slower. A product that became smaller on purpose warns until as many builds came after that
    public const int MostBefore = 5;

    // Still tells the operating system
    private static readonly SupportCalendar _noDates = new([], [], []);

    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    /// <returns>Null when the hub has no such build. With what is missing in the support dates.</returns>
    public static async Task<(BuildDetail? Build, IReadOnlyList<Problem> Problems)> CreateAsync(HubReader reader, SupportReader support, InstanceLimits limits, TimeProvider clock, IReadOnlyList<SupportException> exceptions, Snapshot snapshot, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(limits);

        if (snapshot.Find(id) is not { } project)
        {
            return (null, []);
        }

        var components = project.IsBundle ? [] : await reader.GetComponentsAsync(snapshot, project, cancellationToken).ConfigureAwait(false);
        // A VM has no other versions to compare with
        var other = project.IsBundle || project.IsVm ? null : FindMostUsed(snapshot, project);
        var (calendar, problems) = project.IsBundle ? (null, []) : await support.GetCalendarAsync(snapshot.WithoutDecisions, limits, cancellationToken).ConfigureAwait(false);
        var matches = calendar == null ? null : SupportReader.Compare(calendar, components);
        var bundle = snapshot.Bundles.FirstOrDefault(x => x.Project.Uuid == id);
        // At the same time, because each of them can wait
        var comparing = other == null ? null : ReadOtherAsync(reader, clock, snapshot, other, "The build that most environments use", "the differences to it are not shown", cancellationToken);
        var (shorter, notRead) = project.IsBundle ? (null, null) : await FindShorterAsync(reader, limits.ShortSbomPercent, clock, snapshot, project, components, cancellationToken).ConfigureAwait(false);
        var (compared, notCompared) = comparing == null ? (null, null) : await comparing.ConfigureAwait(false);

        return (new BuildDetail
        {
            Build = snapshot.CreateLink(project),
            IsLatest = snapshot.IsNewest(project),
            Lines = [.. VersionLines.GetLines(project).Order(StringComparer.Ordinal)],
            IsClosed = snapshot.IsRetired(project),
            ImportedAt = project.LastImport,
            AnalyzedAt = project.LastAnalysis,
            IsAnalyzed = IsAnalyzed(snapshot, project),
            NotCheckedBy = snapshot.GetNotLooking(project),
            Environments = snapshot.GetShownEnvironments(project),
            Times = ExpiryView.GetTimes(snapshot, project),
            Contents = [.. (bundle?.Containers ?? new Dictionary<ContainerReference, IReadOnlySet<ApplicationReference>>())
                .OrderBy(x => x.Key.Name, StringComparer.OrdinalIgnoreCase)
                .Select(x => new BundleContent { Container = snapshot.CreateLink(x.Key), Applications = Snapshot.Sort(x.Value.Select(snapshot.CreateLink)) })],
            Bundles = project.IsBundle ? [] : snapshot.CreateLinks(snapshot.GetBundles(project)),
            Related = project.IsBundle ? []
                : project.IsContainer ? Snapshot.Sort(snapshot.Links.GetApplications(project.Name, project.Version).Select(snapshot.CreateLink))
                : snapshot.CreateLinks(snapshot.GetContainers(project)),
            Components = CreateRows(snapshot, project, components),
            OpenFindings = project.IsBundle ? null : snapshot.CountFindings(project),
            Support = calendar is { Products.Count: > 0 } ? SupportViews.CreateForBuild(snapshot, project, matches!, exceptions, support.Today, limits.SupportEndsSoonDays) : null,
            Platforms = matches == null ? [] : PlatformViews.CreateForBuild(matches, calendar!.Platforms, x => support.FindLowestRelease(x, snapshot), support.Today),
            Comparison = compared == null ? null : Compare(snapshot, other!, compared, project, components),
            Vm = project.IsVm ? VmView.CreateDetail(snapshot, project, matches ?? SupportReader.Compare(_noDates, components), support.Today, limits.SupportEndsSoonDays) : null,
            Shorter = shorter,
        }, [.. problems, .. new[] { notRead, notCompared }.OfType<Problem>()]);
    }

    private static async Task<(ShorterSbom? Shorter, Problem? Problem)> FindShorterAsync(HubReader reader, int percent, TimeProvider clock, Snapshot snapshot, HubProject project, IReadOnlyList<BuildComponent> components, CancellationToken cancellationToken)
    {
        var answers = await Task.WhenAll(FindBefore(snapshot, project).Select(ReadAsync)).ConfigureAwait(false);
        // One that is short itself says nothing about the next one. Otherwise the warning would go away with the next upload, and what creates the SBOM can still be broken
        (HubProject Project, int Count)? usual = null;
        foreach (var (before, count, _) in answers)
        {
            if ((count is { } known) && (usual is not { } last || !IsShorter(last.Count, known, percent)))
            {
                usual = (before, known);
            }
        }

        var current = CountComponents(components);
        if (usual is { } found && IsShorter(found.Count, current, percent))
        {
            return (new ShorterSbom(snapshot.CreateLink(found.Project), found.Count, current), null);
        }

        return (null, answers.Select(x => x.Problem).FirstOrDefault(x => x != null));

        async Task<(HubProject Before, int? Count, Problem? Problem)> ReadAsync(HubProject before)
        {
            var (known, problem) = await ReadOtherAsync(reader, clock, snapshot, before, "An earlier build", "nobody knows whether this SBOM is much shorter", cancellationToken).ConfigureAwait(false);
            return (before, known == null ? null : CountComponents(known), problem);
        }
    }

    /// <summary>The components of another build. The rest of the page does not need them, so it waits only a short time. A slow answer is kept for the next time.</summary>
    /// <param name="what">Which build it is, at the start of a sentence.</param>
    /// <param name="missing">What the page cannot say without it.</param>
    private static async Task<(IReadOnlyList<BuildComponent>? Components, Problem? Problem)> ReadOtherAsync(HubReader reader, TimeProvider clock, Snapshot snapshot, HubProject other, string what, string missing, CancellationToken cancellationToken)
    {
        var name = string.IsNullOrEmpty(other.Version) ? what : $"{what}, {other.Version},";
        try
        {
            return (await reader.GetComponentsAsync(snapshot, other, cancellationToken).WaitAsync(_wait, clock, cancellationToken).ConfigureAwait(false), null);
        }
        catch (PluginFailureException ex)
        {
            return (null, new Problem($"{name} could not be read, so {missing}.", ex.Message));
        }
        catch (TimeoutException)
        {
            return (null, new Problem($"{name} is still being read, so {missing}. Open this page again in a moment."));
        }
    }

    public static bool IsShorter(int before, int after, int percent) => (before > 0) && ((before - after) * 100L >= before * (long)percent);

    /// <summary>The last ones that were uploaded before, the oldest first. A build of a version line follows those of the same line, because a correction of an old version can come after a new one.</summary>
    private static IEnumerable<HubProject> FindBefore(Snapshot snapshot, HubProject project)
    {
        // With the same time nobody knows which one was first
        var earlier = snapshot.GetVersions(project).Where(x => (x.Uuid != project.Uuid) && (x.LastImport <= project.LastImport)).OrderBy(x => x.LastImport).ToList();
        var lines = VersionLines.GetLines(project);
        var same = earlier.Where(x => VersionLines.GetLines(x).Overlaps(lines)).ToList();
        return (same.Count > 0 ? same : earlier).TakeLast(MostBefore);
    }

    // As on the tab of the components
    private static int CountComponents(IReadOnlyList<BuildComponent> components) => components.Where(x => !x.IsFile).DistinctBy(x => x.Name).Count();

    // Only when it is another one, because that is what a delivery would replace
    private static HubProject? FindMostUsed(Snapshot snapshot, HubProject project)
    {
        var most = snapshot.GetVersions(project).Where(snapshot.IsInUse).MaxBy(x => snapshot.GetShownEnvironments(x).Count);
        return most?.Uuid == project.Uuid ? null : most;
    }

    private static bool IsAnalyzed(Snapshot snapshot, HubProject project) => project.IsAnalyzed || snapshot.KnowsFindings(project);

    private static List<ComponentRow> CreateRows(Snapshot snapshot, HubProject project, IReadOnlyList<BuildComponent> components)
    {
        var isAnalyzed = IsAnalyzed(snapshot, project);
        var isComplete = snapshot.KnowsFindings(project);
        var findings = snapshot.GetFindings(project)?.ToLookup(x => x.Component.Key);
        var decided = snapshot.Decided.Where(x => x.Project == project.Uuid).ToLookup(x => x.Component.Key);
        var falseAlarms = snapshot.FalseAlarms.Where(x => x.Project == project.Uuid).ToLookup(x => x.Component.Key);
        var covered = snapshot.Covered.Where(x => (x.Project == project.Uuid) && (snapshot.GetGroup(x) == FindingGroup.Covered)).ToLookup(x => x.Component.Key);
        var setAside = snapshot.SetAside.Where(x => (x.Project == project.Uuid) && (snapshot.GetGroup(x) == FindingGroup.SetAside)).ToLookup(x => x.Component.Key);
        var reported = snapshot.GetUnchecked(project)?.GroupBy(x => x.Component).ToDictionary(x => x.Key, GetReported);

        CheckResult GetResult(BuildComponent component, bool isAffected, bool isDecided, bool isFalseAlarm, bool isCovered, bool isSetAside) =>
            isAffected ? CheckResult.Found
            : isSetAside ? CheckResult.SetAside
            : isCovered ? CheckResult.Covered
            : isFalseAlarm ? CheckResult.FalseAlarm
            : isDecided ? CheckResult.Decided
            : reported?.TryGetValue(component.Name, out var result) == true && (result != CheckResult.NotChecked) ? result
            : !component.IsIdentified ? CheckResult.NotIdentified
            : !isAnalyzed || (reported?.ContainsKey(component.Name) == true) || HasNoData(component.Name) ? CheckResult.NotChecked
            : !isComplete || (reported == null) ? CheckResult.Unknown
            : CheckResult.Clean;

        return [.. components
            .Where(x => !x.IsFile)
            .DistinctBy(x => x.Name)
            .Select(x =>
            {
                var own = findings?[x.Name.Key].ToList() ?? [];

                return new ComponentRow
                {
                    Name = x.Name.Name,
                    Version = x.Name.Version,
                    Purl = x.Name.Purl,
                    Result = GetResult(x, own.Count > 0, decided[x.Name.Key].Any(), falseAlarms[x.Name.Key].Any(), covered[x.Name.Key].Any(), setAside[x.Name.Key].Any()),
                    Rating = own.Select(f => f.Vulnerability.GetRating()).MaxBy(r => (r.Severity, r.Score ?? 0)),
                    Findings = CreateFindings(own, f => snapshot.GetUrgentRules(f).Select(r => r.Name)),
                    Decided = CreateFindings(decided[x.Name.Key]),
                    FalseAlarms = CreateFindings(falseAlarms[x.Name.Key]),
                    Covered = CreateFindings(covered[x.Name.Key]),
                    SetAside = CreateFindings(setAside[x.Name.Key], f => FindingViews.GetRules(snapshot, [f]).Select(r => r.Name)),
                };
            })
            // What needs attention first
            .OrderBy(x => x.Result switch { CheckResult.Found => 0, CheckResult.NotIdentified => 1, CheckResult.NotChecked => 2, CheckResult.Decided or CheckResult.FalseAlarm or CheckResult.Covered or CheckResult.SetAside => 3, CheckResult.NoPublicSource => 4, _ => 5 })
            .ThenByDescending(x => x.Rating?.Severity)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Version, StringComparer.Ordinal)];
    }

    // The parts of a cluster with a published name are checked under that name
    private static bool HasNoData(ComponentName name) => (name.Type == "generic") || ((name.Type == "k8s") && (PublishedClusterPart.Find(name.Purl!) == null));

    private static CheckResult GetReported(IEnumerable<UncheckedComponent> reports)
    {
        // Several policies can report it, and what is missing counts
        var missing = reports.Where(x => !x.HasNoPublicSource).ToList();
        return missing.Count == 0 ? CheckResult.NoPublicSource : missing.TrueForAll(x => x.IsIdentified) ? CheckResult.NotChecked : CheckResult.NotIdentified;
    }

    private static IReadOnlyList<ComponentFinding> CreateFindings(IEnumerable<Finding> findings, Func<Finding, IEnumerable<string>>? getRules = null) =>
        [.. findings.GroupBy(FindingKey.Create).Select(x => new ComponentFinding(x.Key.Vulnerability, x.Key.Component) { Rules = getRules == null ? [] : [.. x.SelectMany(getRules).Distinct(StringComparer.Ordinal)] }).OrderBy(x => x.Vulnerability, StringComparer.Ordinal)];

    // What is inside the builds. A decision does not change that
    private static Comparison Compare(Snapshot snapshot, HubProject before, IReadOnlyList<BuildComponent> old, HubProject after, IReadOnlyList<BuildComponent> current)
    {
        var oldVersions = GetVersions(old);
        var newVersions = GetVersions(current);
        var oldFindings = (snapshot.GetAllFindings(before) ?? []).Select(x => x.Vulnerability.Id).ToHashSet(StringComparer.Ordinal);
        var newFindings = (snapshot.GetAllFindings(after) ?? []).Select(x => x.Vulnerability.Id).ToHashSet(StringComparer.Ordinal);
        var isKnown = snapshot.KnowsFindings(before) && snapshot.KnowsFindings(after);
        var (knowsAllBefore, knowsAllAfter) = (snapshot.KnowsAllFindings(before), snapshot.KnowsAllFindings(after));

        return new Comparison
        {
            With = snapshot.CreateLink(before),
            Changes = [.. oldVersions.Keys.Union(newVersions.Keys)
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(x => new ChangedComponent { Name = x.Split('\n')[1], Before = oldVersions.GetValueOrDefault(x) ?? [], After = newVersions.GetValueOrDefault(x) ?? [] })
                .Where(x => !x.Before.SequenceEqual(x.After))],
            // What a source found before is not gone because it did not look again
            Fixed = isKnown && knowsAllAfter ? GetMissing(oldFindings, newFindings, knowsAllBefore) : null,
            Introduced = isKnown && knowsAllBefore ? GetMissing(newFindings, oldFindings, knowsAllAfter) : null,
        };
    }

    // None is an answer only when every source looked at the build that they come from
    private static List<string>? GetMissing(HashSet<string> findings, HashSet<string> others, bool isComplete) =>
        findings.Except(others).Order(StringComparer.Ordinal).ToList() is var missing && (isComplete || (missing.Count > 0)) ? missing : null;

    // By type too, because two kinds of packages can have the same name
    private static Dictionary<string, List<string>> GetVersions(IReadOnlyList<BuildComponent> components) =>
        components
            .Where(x => !x.IsFile)
            .GroupBy(x => $"{x.Name.Type}\n{x.Name.Name}", x => x.Name.Version, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.Distinct().Order(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
}
