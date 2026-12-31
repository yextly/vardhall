using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Decisions;
using Yextly.Vardhall.Hub.Expiry;
using Yextly.Vardhall.Hub.FalseAlarms;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.Rules;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Reading;

/// <summary>What the plugins said, with the links between the entries.</summary>
internal sealed class Snapshot
{
    private readonly Dictionary<Guid, HubProject> _byId;
    private readonly ILookup<(ItemKind Kind, string Name), HubProject> _byName;
    private readonly ILookup<(string Name, string? Version), HubProject> _containers;
    private readonly ILookup<Guid, HubProject> _containersOf;
    private readonly ILookup<(string Name, string? Version), Bundle> _bundlesOfContainer;
    private readonly Dictionary<Guid, IReadOnlyList<string>> _environments;
    private readonly Dictionary<Guid, IReadOnlyList<string>> _shown;
    private readonly ILookup<Guid, Finding>? _allFindings;
    private readonly ILookup<Guid, Finding>? _findings;
    private readonly DecisionSet? _decisions;
    private readonly IReadOnlyList<FindingsAnswer> _answers;
    private readonly Lazy<LinkedNumbers> _exploited;
    private readonly Lazy<IReadOnlySet<string>> _shared;
    private IReadOnlyDictionary<(Guid Project, string Vulnerability), bool>? _affected;
    private IReadOnlySet<Guid>? _running;
    private readonly FalseAlarmSet _falseAlarmSet = FalseAlarmSet.Empty;
    private readonly CoverSet _coverSet = CoverSet.Empty;
    private readonly QuietSet _quietSet = QuietSet.Off;
    private readonly OwnRuleSet _ownRules = OwnRuleSet.Empty;
    private Dictionary<string, StoredVm> _vms = [];

    /// <param name="readAt">When the builds were read.</param>
    /// <param name="inventory">The builds.</param>
    /// <param name="answers">One for each plugin that ever told its findings.</param>
    /// <param name="isComplete">Whether that is every plugin that has findings.</param>
    /// <param name="problems">What is missing or old, in words for the reader of a page.</param>
    /// <param name="places">What the environments, clusters and VMs run.</param>
    /// <param name="contents">What the containers say about themselves.</param>
    /// <param name="support">The support dates, which only some pages wait for. Null when nobody asks for them.</param>
    /// <param name="fixes">What the makers fixed, which no page waits long for. Null when nobody asks for it.</param>
    /// <param name="limits">The limits that it was made with. Null for the defaults.</param>
    public Snapshot(DateTimeOffset readAt, InventoryAnswer inventory, IReadOnlyList<FindingsAnswer> answers, bool isComplete, IReadOnlyList<Problem> problems, IReadOnlyList<Place> places, IReadOnlyList<ContainerContent> contents, Task<SupportReading>? support = null, Task<FixesReading>? fixes = null, InstanceLimits? limits = null)
    {
        var projects = inventory.Projects;
        ReadAt = readAt;
        Limits = limits ?? InstanceLimits.Default;
        Inventory = inventory;
        IsComplete = isComplete;
        Problems = problems;
        Support = support ?? Task.FromResult(new SupportReading([], [], null, [], []));
        Fixes = fixes ?? Task.FromResult(FixesReading.None);
        _answers = answers;
        Contents = ContainerContent.FindCurrent(contents, projects, inventory.Bundles, places.SelectMany(x => x.Links).Select(x => x.Target).Where(x => x.Kind == ItemKind.Container).Select(x => x.Container));
        Links = new BundleLinks(projects, inventory.Bundles, Contents);
        Usage = new PlaceUsage(projects, Links, places);

        _byId = projects.ToDictionary(x => x.Uuid);
        _byName = projects.Where(x => !x.IsBundle && HasSbom(x)).ToLookup(x => x.ProductKey);
        _containers = projects.Where(x => x.IsContainer && HasSbom(x)).ToLookup(x => BundleLinks.GetKey(x.Name, x.Version));
        _containersOf = projects
            .Where(x => x.IsContainer)
            .SelectMany(x => Links.GetApplications(x.Name, x.Version).SelectMany(Links.GetProjects).Select(a => (a.Uuid, Container: x)))
            .ToLookup(x => x.Uuid, x => x.Container);
        _bundlesOfContainer = Links.Bundles
            .SelectMany(x => x.Containers.Keys.Select(c => (Key: BundleLinks.GetKey(c.Name, c.Version), Bundle: x)).DistinctBy(c => c.Key))
            .ToLookup(x => x.Key, x => x.Bundle);
        AllFindings = answers.Count == 0 ? null : [.. answers.SelectMany(x => x.Findings).Where(x => _byId.ContainsKey(x.Project))];
        _allFindings = AllFindings?.ToLookup(x => x.Project);
        _exploited = new(() => LinkedNumbers.Find(AllFindings ?? [], x => x.IsExploited == true));
        _shared = new(() => LinkedNumbers.FindShared(AllFindings ?? []));
        (Findings, _findings, Decided, FalseAlarms, Covered, SetAside, WouldSetAside) = (AllFindings, _allFindings, [], [], [], [], []);

        _environments = projects.ToDictionary(x => x.Uuid, x => (IReadOnlyList<string>)[.. Usage.GetPlaces(x).Order(StringComparer.OrdinalIgnoreCase)]);
        UncheckedItems = Usage.Unchecked;
        _shown = projects.ToDictionary(x => x.Uuid, x => FindShown(x, _environments[x.Uuid]));
        Environments = [.. Usage.Places.Select(x => x.Name).Order(StringComparer.OrdinalIgnoreCase)];
        ShownEnvironments = LeaveOutVms(Environments);
    }

    private Snapshot(Snapshot reading, DecisionSet? decisions, FalseAlarmSet falseAlarms, CoverSet covers, QuietSet quiet, OwnRuleSet own, IReadOnlyList<Problem> problems)
    {
        (ReadAt, Inventory, IsComplete, Problems, Support, Fixes, Links, Environments, UncheckedItems, WithoutDecisions) =
            (reading.ReadAt, reading.Inventory, reading.IsComplete, problems, reading.Support, reading.Fixes, reading.Links, reading.Environments, reading.UncheckedItems, reading);
        (Contents, Usage, Expiry, _shown, ShownEnvironments, _vms) = (reading.Contents, reading.Usage, reading.Expiry, reading._shown, reading.ShownEnvironments, reading._vms);
        (_byId, _byName, _containers, _containersOf, _bundlesOfContainer, _environments, _answers) =
            (reading._byId, reading._byName, reading._containers, reading._containersOf, reading._bundlesOfContainer, reading._environments, reading._answers);
        Limits = reading.Limits;
        (AllFindings, _allFindings, _exploited, _shared) = (reading.AllFindings, reading._allFindings, reading._exploited, reading._shared);

        (_decisions, _falseAlarmSet, _coverSet, _quietSet, _ownRules) = (decisions, falseAlarms, covers, quiet, own);
        var sorted = AllFindings?.ToLookup(GetGroup);
        Findings = sorted == null ? null : [.. sorted[FindingGroup.Open]];
        Decided = sorted == null ? [] : [.. sorted[FindingGroup.Decided]];
        FalseAlarms = sorted == null ? [] : [.. sorted[FindingGroup.FalseAlarm]];
        // Also those that are open, or set aside by a rule, somewhere else
        Covered = sorted == null ? [] : [.. sorted[FindingGroup.Covered], .. sorted[FindingGroup.Open].Concat(sorted[FindingGroup.SetAside]).Where(x => GetExceptions(x).Count > 0)];
        SetAside = sorted == null ? [] : [.. sorted[FindingGroup.SetAside]];
        WouldSetAside = (sorted == null) || (RuleMode != CheckMode.Count) ? [] : [.. sorted[FindingGroup.Open].Where(MatchesLowRisk)];
        _findings = Findings?.ToLookup(x => x.Project);
    }

    public DateTimeOffset ReadAt { get; }

    public InventoryAnswer Inventory { get; }

    /// <summary>What is urgent or too old in it. After a change there is another reading, so whatever is kept for this one stays right.</summary>
    public InstanceLimits Limits { get; }

    /// <summary>Everything in the hub, obsolete builds included.</summary>
    public IReadOnlyList<HubProject> Projects => Inventory.Projects;

    /// <summary>With what the containers say about themselves.</summary>
    public IReadOnlyList<Bundle> Bundles => Links.Bundles;

    /// <summary>What the containers say about themselves, without those that are gone.</summary>
    public IReadOnlyList<ContainerContent> Contents { get; }

    public BundleLinks Links { get; }

    /// <summary>The open ones of all the plugins together. Null when none of them ever answered.</summary>
    public IReadOnlyList<Finding>? Findings { get; }

    /// <summary>The ones that a decision counts for.</summary>
    public IReadOnlyList<Finding> Decided { get; }

    /// <summary>The ones that a maker proves wrong, and that nobody decided about.</summary>
    public IReadOnlyList<Finding> FalseAlarms { get; }

    /// <summary>The ones that an exception counts for in at least one environment. Where it does not count, the same one is open too.</summary>
    public IReadOnlyList<Finding> Covered { get; }

    /// <summary>The ones that a rule sets aside.</summary>
    public IReadOnlyList<Finding> SetAside { get; }

    /// <summary>The open ones that the rule for low risk would set aside. Empty when it does not only count.</summary>
    public IReadOnlyList<Finding> WouldSetAside { get; }

    /// <summary>What the rule for low risk does.</summary>
    public CheckMode RuleMode => _quietSet.Mode;

    /// <summary>Whether any rule sets something aside, or would when it matched. One that is on and cannot be used could.</summary>
    public bool HasRuleToSetAside => (RuleMode == CheckMode.On) || _ownRules.CanSetAside || _quietSet.IsStopped;

    /// <summary>Everything that was found, whatever somebody decided about it.</summary>
    public IReadOnlyList<Finding>? AllFindings { get; }

    /// <summary>The vulnerabilities of each build. False for those that are only false alarms. Made once, because one page asks for it many times.</summary>
    /// <remarks>By vulnerability and not by component, because the newest build can have it in another version of the component. Also what somebody decided about, because it is still there.</remarks>
    public IReadOnlyDictionary<(Guid Project, string Vulnerability), bool> AffectedBuilds => LazyInitializer.EnsureInitialized(ref _affected, () =>
        (AllFindings ?? []).GroupBy(x => (x.Project, x.Vulnerability.Id)).ToDictionary(x => x.Key, x => x.Any(f => GetGroup(f) != FindingGroup.FalseAlarm)));

    /// <summary>The same reading as it was kept. Whoever keeps something for a reading compares it with this one.</summary>
    public Snapshot WithoutDecisions { get => field ?? this; }

    /// <summary>Whether every plugin told its findings. Otherwise there can be more, so none is not zero.</summary>
    public bool IsComplete { get; }

    /// <summary>Whether an answer of a plugin that can know vulnerabilities is missing or too old. Then nothing closes by itself, because it could say that attackers use it.</summary>
    public bool MissesFindings => !IsComplete || _answers.Any(x => x.IsTooOld);

    /// <summary>Whether a rule can say something. It needs every source, none that is silent for too long, and no rule that is on and cannot be used.</summary>
    public bool IsEnoughForRules => !MissesFindings && !_quietSet.IsStopped;

    /// <summary>What could not be read, in words for the reader of a page.</summary>
    public IReadOnlyList<Problem> Problems { get; }

    /// <summary>Also those that run nothing the hub knows.</summary>
    public IReadOnlyList<string> Environments { get; }

    /// <summary>The ones to list and to count. A VM is there only when it is in no other one, because it has a list of its own.</summary>
    public IReadOnlyList<string> ShownEnvironments { get; }

    /// <summary>What the environments, clusters and VMs run.</summary>
    public PlaceUsage Usage { get; }

    /// <summary>When each build and each link ends. Null when that could not be read.</summary>
    public ExpiryPlan? Expiry { get; private set; }

    /// <summary>Whether somebody ended it. Without the times, the tag in the hub says the same.</summary>
    public bool IsRetired(HubProject project) => Expiry?.Record.IsRetired(project) ?? VersionLines.IsMarkedForPruning(project);

    /// <summary>What the environments run and the hub has no SBOM for.</summary>
    public IReadOnlyList<UncheckedItem> UncheckedItems { get; }

    /// <summary>Never fails. A source outside can be slow, and most pages do not need it.</summary>
    public Task<SupportReading> Support { get; }

    /// <summary>Never fails, for the same reason.</summary>
    public Task<FixesReading> Fixes { get; }

    /// <summary>Right after it was made, because the calculation needs the rest of it.</summary>
    public Snapshot AddExpiry(ExpiryRecord? record, DateTimeOffset now)
    {
        Expiry = record == null ? null : ExpiryPlan.Create(this, record, Limits, now);
        return this;
    }

    /// <summary>Right after it was made too.</summary>
    /// <param name="vms">What Vardhall knows about the last SBOM of each.</param>
    public Snapshot AddVms(IReadOnlyList<StoredVm> vms)
    {
        _vms = vms.ToDictionary(x => x.Name, StringComparer.Ordinal);
        return this;
    }

    /// <summary>What Vardhall knows about the last SBOM of a VM. Null for a device from before it knew VMs.</summary>
    public StoredVm? FindUpload(HubProject vm)
    {
        ArgumentNullException.ThrowIfNull(vm);
        return vm.IsVm && (vm.Version == null) ? _vms.GetValueOrDefault(EnvironmentTags.Normalize(vm.Name)) : null;
    }

    /// <summary>From when the packages of a VM are. An old file can be uploaded today, and the hub can take a new one without importing it.</summary>
    public DateTimeOffset? GetSbomTime(HubProject vm) => FindUpload(vm)?.SbomCreatedAt is { } time && (time < vm.LastImport) ? time : vm.LastImport;

    /// <summary>Whether the SBOM of a VM is so old that nobody knows what is installed there now, also while a link keeps it active.</summary>
    public bool IsSbomOld(HubProject vm) => ReadAt - GetSbomTime(vm) > Limits.Expiry;

    /// <summary>An entry without an import comes from a failed upload, and says nothing about the build.</summary>
    public static bool HasSbom(HubProject project) => project.LastImport != null;

    /// <summary>The same reading, where the findings with a decision are not open any more.</summary>
    public Snapshot With(DecisionSet decisions) => new(WithoutDecisions, decisions, _falseAlarmSet, _coverSet, _quietSet, _ownRules, Problems);

    /// <summary>The same reading, where the false alarms are not open any more.</summary>
    /// <param name="falseAlarms">What the makers prove.</param>
    /// <param name="problems">What is missing or old in it, in words for the reader of a page.</param>
    public Snapshot With(FalseAlarmSet falseAlarms, IReadOnlyList<Problem> problems) => new(WithoutDecisions, _decisions, falseAlarms, _coverSet, _quietSet, _ownRules, [.. Problems, .. problems]);

    /// <summary>The same reading, where the vulnerabilities of products with an exception are not open any more.</summary>
    /// <param name="covers">What the exceptions count for.</param>
    /// <param name="problems">What is missing in it, in words for the reader of a page.</param>
    public Snapshot With(CoverSet covers, IReadOnlyList<Problem> problems) => new(WithoutDecisions, _decisions, _falseAlarmSet, covers, _quietSet, _ownRules, [.. Problems, .. problems]);

    /// <summary>The same reading, where what the rules set aside is not open any more.</summary>
    /// <param name="quiet">What the rule for low risk matches.</param>
    /// <param name="own">What the rules do that people wrote.</param>
    /// <param name="problems">Why they do nothing, in words for the reader of a page.</param>
    public Snapshot With(QuietSet quiet, OwnRuleSet own, IReadOnlyList<Problem> problems) => new(WithoutDecisions, _decisions, _falseAlarmSet, _coverSet, quiet, own, [.. Problems, .. problems]);

    /// <summary>The same reading with more to say about it.</summary>
    public Snapshot With(IReadOnlyList<Problem> problems) => new(WithoutDecisions, _decisions, _falseAlarmSet, _coverSet, _quietSet, _ownRules, [.. Problems, .. problems]);

    /// <summary>A decision comes first, because a person looked at it. Without one, what attackers used once stays open.</summary>
    public FindingGroup GetGroup(Finding finding) =>
        GetDecisions(finding).Any() ? FindingGroup.Decided : RemembersAttacks(finding) ? FindingGroup.Open : _falseAlarmSet.IsClosed(finding) ? FindingGroup.FalseAlarm : IsCoveredCompletely(finding) ? FindingGroup.Covered : IsSetAside(finding) ? FindingGroup.SetAside : FindingGroup.Open;

    public IReadOnlyList<Finding> GetFindings(FindingGroup group) => group switch
    {
        FindingGroup.Decided => Decided,
        FindingGroup.FalseAlarm => FalseAlarms,
        FindingGroup.Covered => Covered,
        FindingGroup.SetAside => SetAside,
        FindingGroup.WouldSetAside => WouldSetAside,
        _ => Findings ?? [],
    };

    /// <summary>Why a finding is a false alarm, also when it stays open. Null when nothing says that it is one.</summary>
    public Evidence? GetEvidence(Finding finding) => _falseAlarmSet.Find(finding);

    /// <summary>Whether it is a false alarm that is open only because an answer of a plugin is missing or too old.</summary>
    public bool IsHeldBack(Finding finding) => _falseAlarmSet.IsHeldBack(finding) && (GetGroup(finding) == FindingGroup.Open) && !RemembersAttacks(finding);

    /// <summary>Whether the rule for low risk is about it, also while it only counts. What attackers used once, or another rule marks as urgent, is never set aside.</summary>
    public bool MatchesLowRisk(Finding finding) => _quietSet.Matches(finding) && !RemembersAttacks(finding) && !HasUrgentRule(finding);

    /// <summary>The rules that people wrote and that set it aside. Only for one that is set aside.</summary>
    public IReadOnlyList<StoredRule> GetSetAsideRules(Finding finding) => _ownRules.FindSetAside(finding);

    /// <summary>The rules that mark it as urgent. It counts only for an open one, because a person knew the case and a rule does not.</summary>
    public IReadOnlyList<StoredRule> GetUrgentRules(Finding finding) => _ownRules.FindUrgent(finding);

    /// <summary>Whether a rule that is on marks it as urgent, whatever a person decided.</summary>
    public bool HasUrgentRule(Finding finding) => _ownRules.FindUrgent(finding).Count > 0;

    /// <summary>Whether another rule would set it aside without this one, which marks it as urgent.</summary>
    public bool IsOpenOnlyBecauseOf(StoredRule rule, Finding finding) =>
        (GetUrgentRules(finding) is [var only]) && (only.Id == rule.Id) && !RemembersAttacks(finding) && (GetGroup(finding) == FindingGroup.Open)
        && (((RuleMode == CheckMode.On) && _quietSet.Matches(finding)) || (_ownRules.FindMatching(finding).Count > 0));

    /// <summary>What a rule can be limited to. Null when the hub does not know the build.</summary>
    public ProductName? GetProduct(Finding finding) => Find(finding.Project) is { } project ? new() { Kind = GetKind(project), Name = project.Name } : null;

    // What attackers used once does not come here
    private bool IsSetAside(Finding finding) => ((RuleMode == CheckMode.On) && MatchesLowRisk(finding)) || (_ownRules.FindSetAside(finding).Count > 0);

    /// <summary>Whether it is open because attackers used it once, although no source says it any more. Only a decision closes it.</summary>
    public bool IsKeptOpen(Finding finding) => IsForgotten(finding) && RemembersAttacks(finding);

    /// <summary>The same where nobody ever decided. Then it only keeps the rule from it.</summary>
    public bool IsKeptFromRule(Finding finding) => IsForgotten(finding) && !RemembersAttacks(finding) && (_quietSet.IsKeptOpen(finding) || _ownRules.IsKeptOpen(finding));

    /// <summary>Whether the rule could be about it, and a value is missing, or a source did not look at the build.</summary>
    public bool IsMissingValues(Finding finding) => !RemembersAttacks(finding) && !HasUrgentRule(finding) && _quietSet.IsMissingValues(finding);

    /// <summary>Whether a source says that attackers use it, also under a linked number.</summary>
    public bool IsExploited(Finding finding) => _exploited.Value.Include(finding.Vulnerability);

    /// <summary>Whether attackers use it, or used it once.</summary>
    public bool WasExploited(Finding finding) => IsExploited(finding) || RemembersAttacks(finding) || _quietSet.WasAttacked(finding);

    /// <summary>The decisions that count for a finding.</summary>
    public IEnumerable<Decision> GetDecisions(Finding finding) =>
        _decisions?.Find(this, finding) ?? [];

    /// <summary>Whether a decision is about the same problem in the same version of the component.</summary>
    public bool IsAbout(Decision decision, Finding finding) => DecisionRules.IsAbout(decision, finding, _shared.Value);

    /// <summary>Whether it is about it, and for its build. It can have ended.</summary>
    public bool Covers(Decision decision, Finding finding) => DecisionRules.Covers(decision, _byId[finding.Project], finding, _shared.Value);

    /// <summary>Whether a newer decision counts for a finding instead of this one, also when the newer one ended.</summary>
    public bool IsReplaced(Decision decision, Finding finding) => _decisions?.IsReplaced(decision, this, finding) == true;

    /// <summary>Whether somebody should look again, because attackers use it since the decision. It is still decided.</summary>
    public bool NeedsNewLook(Finding finding) => GetDecisions(finding).ToList() is { Count: > 0 } decisions && decisions.TrueForAll(x => !DecisionRules.KnowsAttackers(x, IsExploited(finding)));

    /// <summary>The exceptions that count for a finding in at least one environment.</summary>
    public IReadOnlyList<SupportException> GetExceptions(Finding finding) => GetCover(finding).Exceptions;

    private Cover GetCover(Finding finding) => RemembersAttacks(finding) ? Cover.None : _coverSet.Find(finding);

    /// <summary>The environments where a finding is in this group. An exception can count for only some of those that use the build.</summary>
    /// <param name="finding">One that is in the group.</param>
    /// <param name="group">Null for every environment that uses the build.</param>
    public IEnumerable<string> GetEnvironments(Finding finding, FindingGroup? group)
    {
        var environments = _environments[finding.Project];
        var covered = GetCover(finding).Places;
        return group switch
        {
            FindingGroup.Open or FindingGroup.SetAside or FindingGroup.WouldSetAside when covered.Count > 0 => environments.Except(covered, StringComparer.Ordinal),
            FindingGroup.Covered => covered,
            _ => environments,
        };
    }

    private bool IsForgotten(Finding finding) => (GetGroup(finding) == FindingGroup.Open) && !IsExploited(finding);

    /// <summary>From when everything is that is said about an environment. Null when that is not known.</summary>
    public DateTimeOffset? GetDataTime(string environment)
    {
        var name = EnvironmentTags.Normalize(environment);
        var here = Usage.Places.Where(x => x.Name == name).ToList();
        var own = here.SelectMany(x => x.Links).ToList();
        // What a cluster shares runs in the environment too, so the oldest of all counts
        var clusters = own.Where(x => x.Target.Kind == ItemKind.Cluster).Select(x => EnvironmentTags.Normalize(x.Target.Name)).ToHashSet(StringComparer.Ordinal);
        if (clusters.Any(x => !Usage.Places.Any(p => (p.Kind == ItemKind.Cluster) && (p.Name == x))))
        {
            // Nobody reported what the cluster shares
            return null;
        }

        var shared = Usage.Places.Where(x => (x.Kind == ItemKind.Cluster) && clusters.Contains(x.Name)).ToList();
        // Most servers run nothing that somebody has to report
        var vms = here.Concat(shared).SelectMany(Usage.GetTargets).Where(x => x.Kind == ItemKind.Vm).Select(x => EnvironmentTags.Normalize(x.Name)).ToHashSet(StringComparer.Ordinal);
        var times = own.Concat(shared.Concat(Usage.Places.Where(x => (x.Kind == ItemKind.Vm) && vms.Contains(x.Name))).SelectMany(x => x.Links)).Select(x => x.DataFrom).ToList();
        return times.Contains(null) ? null : times.Min();
    }

    public HubProject? Find(Guid id) => _byId.GetValueOrDefault(id);

    /// <summary>The environments that use a build, through its containers too.</summary>
    public IReadOnlyList<string> GetEnvironments(HubProject project) => _environments[project.Uuid];

    /// <summary>The ones to list and to count for a build, in the same order.</summary>
    public IReadOnlyList<string> GetShownEnvironments(HubProject project) => _shown[project.Uuid];

    /// <summary>The same for names from <see cref="GetEnvironments(Finding, FindingGroup?)"/>.</summary>
    public IReadOnlyList<string> LeaveOutVms(IEnumerable<string> names) => Usage.LeaveOutVms(names);

    /// <summary>Whether an environment, a cluster or a VM has it, also when it is a VM with something on it.</summary>
    public bool IsLinked(HubProject project) => _environments[project.Uuid].Count > 0;

    /// <summary>Whether something has it, or it is a VM that runs. A VM sends its packages itself, so it is there without any environment.</summary>
    public bool IsInUse(HubProject project) => IsInUse(project, _environments[project.Uuid]);

    /// <summary>The same when only some of the places count.</summary>
    /// <param name="project">The build.</param>
    /// <param name="places">The ones that count, such as those that no exception covers.</param>
    public bool IsInUse(HubProject project, IEnumerable<string> places)
    {
        ArgumentNullException.ThrowIfNull(project);

        // What runs on a VM says nothing about its age
        return !project.IsVm ? places.Any()
            : Running.Contains(project.Uuid) ? !IsLinked(project) || places.Any()
            : places.Any(x => (x != EnvironmentTags.Normalize(project.Name)) || !Usage.IsVm(x));
    }

    /// <summary>The same for a finding in this group.</summary>
    /// <param name="finding">One that is in the group.</param>
    /// <param name="group">Null for all of them.</param>
    public bool IsInUse(Finding finding, FindingGroup? group) => IsInUse(_byId[finding.Project], GetEnvironments(finding, group));

    // The VMs with a time of their own that is not over
    private IReadOnlySet<Guid> Running => WithoutDecisions == this
        ? LazyInitializer.EnsureInitialized(ref _running, () => Projects.Where(x => x.IsVm && x.IsActive && HasSbom(x) && IsNewest(x) && !IsRetired(x) && (Expiry?.Find(x)?.State != EndState.Over)).Select(x => x.Uuid).ToHashSet())
        : WithoutDecisions.Running;

    public bool IsUsedIn(HubProject project, string environment) => _environments[project.Uuid].Contains(EnvironmentTags.Normalize(environment), StringComparer.Ordinal);

    /// <summary>The containers that ship an application.</summary>
    public IEnumerable<HubProject> GetContainers(HubProject application) => _containersOf[application.Uuid];

    public IEnumerable<HubProject> GetContainers(ContainerReference container) => _containers[BundleLinks.GetKey(container.Name, container.Version)];

    public IEnumerable<HubProject> GetBundles(HubProject project) =>
        project.IsContainer ? _bundlesOfContainer[BundleLinks.GetKey(project.Name, project.Version)].Select(x => x.Project) : project.IsApplication ? Links.GetBundles(project) : [];

    /// <summary>All the versions of the same application or container, itself included.</summary>
    public IEnumerable<HubProject> GetVersions(HubProject project) => _byName[project.ProductKey];

    /// <summary>The one that is marked as the latest. The one SBOM of a VM is its newest, and a device with a version is from before Vardhall knew VMs.</summary>
    public HubProject? GetNewest(HubProject project)
    {
        ArgumentNullException.ThrowIfNull(project);

        return project.IsVm
            ? GetVersions(project).OrderBy(x => x.Version != null).ThenByDescending(x => x.LastImport).FirstOrDefault()
            : GetVersions(project).FirstOrDefault(x => x.IsLatest);
    }

    public bool IsNewest(HubProject project)
    {
        ArgumentNullException.ThrowIfNull(project);

        // One without an SBOM has no newest one
        return project.IsVm && (GetNewest(project) is { } newest) ? newest.Uuid == project.Uuid : project.IsLatest || (project.IsVm && (project.Version == null));
    }

    /// <summary>Whether nothing more can be in this build than its findings: every plugin knows it, and at least one looked.</summary>
    public bool KnowsFindings(HubProject project) =>
        project.IsActive && HasSbom(project) && IsComplete && _answers.All(x => x.Builds.ContainsKey(project.Uuid)) && _answers.Any(x => x.Builds[project.Uuid].IsChecked);

    /// <summary>Whether something in use was not looked at, so that no findings there are no answer.</summary>
    /// <param name="environment">Null for all of them.</param>
    public bool HasUnknownInUse(string? environment = null) =>
        !IsComplete
        || UncheckedItems.Any(x => (environment == null) || (x.Environment == EnvironmentTags.Normalize(environment)))
        || Projects.Any(x => !x.IsBundle && (environment == null ? IsInUse(x) : IsUsedIn(x, environment)) && (!HasSbom(x) || !KnowsFindings(x)));

    /// <summary>The plugins that did not look at a build, while another one did. Its findings are known, but there can be more.</summary>
    public IReadOnlyList<string> GetNotLooking(HubProject project)
    {
        // One that has no result for it did not look at its last SBOM
        var checks = _answers.ToLookup(x => x.Builds.GetValueOrDefault(project.Uuid).IsChecked, x => x.Plugin);
        return checks.Contains(true) ? [.. checks[false].Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase)] : [];
    }

    /// <summary>Whether every source looked at a build, so what is not found is not there.</summary>
    public bool KnowsAllFindings(HubProject project) => KnowsFindings(project) && (GetNotLooking(project).Count == 0);

    /// <summary>Where a rule can set something aside. A source that did not look at a build did not agree either.</summary>
    public IReadOnlySet<Guid> GetBuildsForRules() => IsEnoughForRules ? Projects.Where(KnowsAllFindings).Select(x => x.Uuid).ToHashSet() : [];

    /// <summary>Whether there can be more in use than what was found, because a source did not look at something.</summary>
    /// <param name="environment">Null for all of them.</param>
    public bool CanHaveMoreInUse(string? environment = null) =>
        HasUnknownInUse(environment) || Projects.Any(x => !x.IsBundle && (environment == null ? IsInUse(x) : IsUsedIn(x, environment)) && !KnowsAllFindings(x));

    /// <summary>The same for the newest builds that nobody uses yet. One marked for pruning is never looked at again, on purpose.</summary>
    public bool CanHaveMoreInNewest() => Projects.Any(x => !x.IsBundle && IsNewest(x) && !IsInUse(x) && !IsRetired(x) && !KnowsAllFindings(x));

    /// <summary>The open ones. Null when they are not known. Never empty because a plugin did not answer or did not look.</summary>
    public IReadOnlyList<Finding>? GetFindings(HubProject project) => GetFindings(_findings, project);

    /// <summary>The ones that are open in this environment, by the same rules.</summary>
    public IReadOnlyList<Finding>? GetFindings(HubProject project, string environment) =>
        GetFindings(project) is { } findings ? [.. findings.Where(x => GetEnvironments(x, FindingGroup.Open).Contains(EnvironmentTags.Normalize(environment), StringComparer.Ordinal))] : null;

    /// <summary>The same with those that somebody decided about.</summary>
    public IReadOnlyList<Finding>? GetAllFindings(HubProject project) => GetFindings(_allFindings, project);

    public int? CountFindings(HubProject project) => GetFindings(project)?.DistinctBy(FindingKey.Create).Count();

    /// <summary>What no plugin checked. Null when no plugin can tell.</summary>
    public IReadOnlyList<UncheckedComponent>? GetUnchecked(HubProject project)
    {
        var telling = _answers.Where(x => x.Builds.GetValueOrDefault(project.Uuid).KnowsUnchecked).ToList();
        if (telling.Count == 0)
        {
            return null;
        }

        // What is missing counts, so it comes first. What one plugin checked is checked. A plugin that did not look at the build at all says nothing about its components
        var looking = telling.Where(x => x.Builds[project.Uuid].IsChecked).ToList();
        var reports = looking.Count > 0 ? looking : telling;
        return reports.Count == 1
            ? [.. reports[0].Unchecked[project.Uuid]]
            : [.. reports.SelectMany(x => x.Unchecked[project.Uuid].OrderBy(c => c.HasNoPublicSource).DistinctBy(c => c.Component)).OrderBy(x => x.HasNoPublicSource).GroupBy(x => x.Component).Where(x => (looking.Count == 0) || (x.Count() == looking.Count)).Select(x => x.First())];
    }

    /// <summary>The different components of these builds in use that were not checked. Null when that is not known for one of them.</summary>
    public (int? NotChecked, int? NotIdentified) CountUnchecked(IEnumerable<HubProject> projects)
    {
        // Where nobody looked, an empty report is no answer
        var reports = projects.Select(x => (Items: GetUnchecked(x), IsKnown: !HasSbom(x) || _answers.Any(a => a.Builds.GetValueOrDefault(x.Uuid) is { IsChecked: true, KnowsUnchecked: true }))).ToList();
        if ((_answers.Count == 0) || reports.Exists(x => !x.IsKnown))
        {
            return (null, null);
        }

        // Where no source outside can know a component, none is missing
        var components = reports.SelectMany(x => x.Items ?? []).Where(x => !x.HasNoPublicSource).DistinctBy(x => x.Component).ToList();
        return (components.Count(x => x.IsIdentified), components.Count(x => !x.IsIdentified));
    }

    public static BuildKind GetKind(HubProject project) => project.Kind switch
    {
        ItemKind.Bundle => BuildKind.Bundle,
        ItemKind.Container => BuildKind.Container,
        ItemKind.Cluster => BuildKind.Cluster,
        ItemKind.Vm => BuildKind.Vm,
        _ => BuildKind.Application,
    };

    public BuildLink CreateLink(HubProject project) => new()
    {
        Id = project.Uuid,
        Kind = GetKind(project),
        Name = project.Name,
        Version = project.Version ?? "",
        IsActive = project.IsActive,
    };

    /// <summary>For something that runs somewhere, or should. Without an id when it has no SBOM.</summary>
    public BuildLink CreateLink(LinkTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);

        return target.Kind switch
        {
            ItemKind.Container => CreateLink(target.Container),
            ItemKind.Application => CreateLink(new ApplicationReference { Name = target.Name, Version = target.Version ?? "" }),
            ItemKind.Vm => Usage.FindVm(target) is { } vm && HasSbom(vm) ? CreateLink(vm) : new BuildLink { Kind = BuildKind.Vm, Name = target.Name, Version = "" },
            _ => new BuildLink { Kind = BuildKind.Bundle, Name = target.Name, Version = target.Version ?? "" },
        };
    }

    public BuildLink CreateLink(ContainerReference container) =>
        GetContainers(container).FirstOrDefault() is { } project ? CreateLink(project) : new BuildLink { Kind = BuildKind.Container, Name = container.Name, Version = container.Version };

    public BuildLink CreateLink(ApplicationReference application) =>
        Links.GetProjects(application).FirstOrDefault() is { } project ? CreateLink(project) : new BuildLink { Kind = BuildKind.Application, Name = application.Name, Version = application.Version };

    public IReadOnlyList<BuildLink> CreateLinks(IEnumerable<HubProject> projects) => Sort(projects.DistinctBy(x => x.Uuid).Select(CreateLink));

    public static IReadOnlyList<BuildLink> Sort(IEnumerable<BuildLink> builds) =>
        [.. builds.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Version, StringComparer.OrdinalIgnoreCase)];

    /// <summary>Whether attackers used it once, and somebody decided about it. Also when no source says it now.</summary>
    public bool RemembersAttacks(Finding finding) => _decisions?.RemembersAttacks(this, finding) == true;

    // The newest build stays open, because the next delivery would bring it to the others. A VM is not delivered
    private bool IsCoveredCompletely(Finding finding)
    {
        var (cover, project) = (GetCover(finding), _byId[finding.Project]);
        return (cover.Exceptions.Count > 0)
            && (cover.Exceptions.Any(x => x.IsEverywhere) || ((project.IsVm || !IsNewest(project)) && (cover.Places.Count == _environments[project.Uuid].Count)));
    }

    // A VM is not in itself
    private IReadOnlyList<string> FindShown(HubProject project, IReadOnlyList<string> names) =>
        [.. LeaveOutVms(names).Where(x => !project.IsVm || (x != EnvironmentTags.Normalize(project.Name)) || !Usage.IsVm(x))];

    private List<Finding>? GetFindings(ILookup<Guid, Finding>? all, HubProject project)
    {
        if ((all == null) || !project.IsActive || !HasSbom(project))
        {
            return null;
        }

        List<Finding> findings = [.. all[project.Uuid]];
        return (findings.Count > 0) || KnowsFindings(project) ? findings : null;
    }
}
