using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Decisions;
using Yextly.Vardhall.Hub.FalseAlarms;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Rules;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Views;

internal static class FindingViews
{
    /// <param name="snapshot">The reading.</param>
    /// <param name="use">Which builds. Null for all.</param>
    /// <param name="severities">Only these. Empty for all.</param>
    /// <param name="group">The open ones, or another group.</param>
    /// <param name="isUrgent">Only the urgent ones.</param>
    /// <param name="needsNewLook">Only the ones that somebody should decide about again.</param>
    /// <param name="environment">Only what this environment uses. Null for all.</param>
    /// <param name="component">Only this version of a component. Null for all.</param>
    /// <param name="isByComponent">Whether to return components, and not each vulnerability.</param>
    /// <param name="take">The longest list to return.</param>
    public static FindingList GetList(Snapshot snapshot, FindingUse? use, IReadOnlyCollection<Severity> severities, FindingGroup group, bool isUrgent, bool needsNewLook, string? environment, string? component, bool isByComponent, int take)
    {
        IEnumerable<FindingSummary> SummarizeAll(FindingGroup other, bool isNewLook = false) => Summarize(snapshot, environment, other, isNewLook).Where(x => (component == null) || (x.Component == component));

        var all = SummarizeAll(group, needsNewLook).ToList();
        bool HasSeverity(FindingSummary summary) => (severities.Count == 0) || severities.Contains(summary.Rating.Severity);
        bool HasUse(FindingSummary summary) => (use == null) || (summary.Use == use);

        bool HasUrgency(FindingSummary summary) => !isUrgent || summary.IsUrgent;

        var summaries = all.Where(x => HasSeverity(x) && HasUrgency(x)).ToList();
        var matching = summaries.Where(HasUse).ToList();

        int Count(FindingGroup other) => (other == group) && !needsNewLook ? matching.Count : SummarizeAll(other).Count(x => HasSeverity(x) && HasUse(x) && HasUrgency(x));
        var newLook = SummarizeAll(FindingGroup.Decided, isNewLook: true).Count(x => HasSeverity(x) && HasUse(x) && HasUrgency(x));

        int? wouldSetAside = snapshot.RuleMode == CheckMode.Count ? Count(FindingGroup.WouldSetAside) : null;

        // None in use is not zero while something in use was not looked at, also when a build that nobody uses has some
        var isNoneInUse = use == FindingUse.InUse ? !all.Exists(HasUse) : all.Count == 0;
        // While a source is silent, nobody knows what a rule would match
        var isRuleStopped = !snapshot.IsEnoughForRules && (((group == FindingGroup.SetAside) && snapshot.HasRuleToSetAside) || ((group == FindingGroup.WouldSetAside) && (snapshot.RuleMode == CheckMode.Count)));
        if ((snapshot.Findings == null) || isRuleStopped || ((all.Count == 0) && !snapshot.IsComplete) || ((group == FindingGroup.Open) && isNoneInUse && snapshot.HasUnknownInUse(environment)))
        {
            return new FindingList { Counts = null, Items = [], Total = 0, NeedNewLook = newLook, Decided = Count(FindingGroup.Decided), FalseAlarms = Count(FindingGroup.FalseAlarm), Covered = Count(FindingGroup.Covered), SetAside = Count(FindingGroup.SetAside), WouldSetAside = wouldSetAside };
        }

        var components = isByComponent ? SummarizeComponents(snapshot, environment, group, needsNewLook, matching).ToList() : null;
        return new FindingList
        {
            Counts = Enum.GetValues<FindingUse>().ToDictionary(x => x, x => summaries.Count(s => s.Use == x)),
            Severities = all.Where(x => HasUse(x) && HasUrgency(x)).CountBy(x => x.Rating.Severity).ToDictionary(),
            Items = isByComponent ? [] : [.. matching.Take(take)],
            Components = components == null ? null : [.. components.Take(take)],
            TotalComponents = components?.Count ?? 0,
            Builds = component == null ? [] : GetBuilds(snapshot, [.. Find(snapshot, environment, group, needsNewLook).Where(x => x.Component.Key == component)], [.. matching.Take(take)]),
            Urgent = all.Count(x => x.IsUrgent && HasSeverity(x) && HasUse(x)),
            WithoutLikelihood = all.Count(x => !x.IsUrgent && (x.Likelihood == null) && HasSeverity(x) && HasUse(x)),
            Total = matching.Count,
            CanBeMore = (group == FindingGroup.Open)
                && (((use is null or FindingUse.InUse) && snapshot.CanHaveMoreInUse(environment))
                    // What an environment uses is in use
                    || ((use is null or FindingUse.Newest) && (environment == null) && snapshot.CanHaveMoreInNewest())),
            NeedNewLook = newLook,
            Decided = Count(FindingGroup.Decided),
            FalseAlarms = Count(FindingGroup.FalseAlarm),
            Covered = Count(FindingGroup.Covered),
            SetAside = Count(FindingGroup.SetAside),
            WouldSetAside = wouldSetAside,
        };
    }

    /// <summary>What attackers use first, then the other urgent ones, and in each group the ones in the most environments.</summary>
    /// <remarks>A finding can be open in one build and decided or a false alarm in another, or covered in one environment and not in another. Then it is in each of the lists, each with its own builds.</remarks>
    public static IEnumerable<FindingSummary> Summarize(Snapshot snapshot, string? environment = null, FindingGroup group = FindingGroup.Open, bool needsNewLook = false)
    {
        var findings = Find(snapshot, environment, group, needsNewLook).ToList();

        return findings
            .GroupBy(FindingKey.Create)
            .Select(x => Summarize(snapshot, x.Key, [.. x], group))
            .OrderByDescending(x => x.IsExploited)
            .ThenByDescending(x => x.IsUrgent)
            .ThenByDescending(x => x.Environments)
            .ThenByDescending(x => x.Rating.Severity)
            .ThenByDescending(x => x.Rating.Score ?? 0)
            .ThenBy(x => x.ComponentName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Vulnerability, StringComparer.Ordinal);
    }

    private static IEnumerable<Finding> Find(Snapshot snapshot, string? environment, FindingGroup group, bool needsNewLook) =>
        snapshot.GetFindings(group).Where(x => (!needsNewLook || snapshot.NeedsNewLook(x)) && ((environment == null) || snapshot.GetEnvironments(x, group).Contains(EnvironmentTags.Normalize(environment), StringComparer.Ordinal)));

    // In the same order as the vulnerabilities, so what is urgent comes first
    private static IEnumerable<ComponentSummary> SummarizeComponents(Snapshot snapshot, string? environment, FindingGroup group, bool needsNewLook, IReadOnlyList<FindingSummary> summaries)
    {
        var keys = summaries.Select(x => new FindingKey(x.Vulnerability, x.Component)).ToHashSet();
        var findings = Find(snapshot, environment, group, needsNewLook).Where(x => keys.Contains(FindingKey.Create(x))).ToLookup(x => x.Component.Key);

        return summaries
            .GroupBy(x => x.Component)
            .Select(x =>
            {
                var environments = findings[x.Key].ToLookup(f => f.Project, f => snapshot.GetEnvironments(f, group).ToList());
                return new ComponentSummary
                {
                    Component = x.Key,
                    Name = x.First().ComponentName,
                    Version = x.First().ComponentVersion,
                    Vulnerabilities = x.Count(),
                    Urgent = x.Count(f => f.IsUrgent),
                    Exploited = x.Count(f => f.IsExploited),
                    Worst = x.Select(f => f.Rating).MaxBy(r => (r.Severity, r.Score ?? 0))!,
                    Environments = snapshot.LeaveOutVms(environments.SelectMany(e => e).SelectMany(e => e)).Count,
                    Products = GetProducts(snapshot, GetProjects(snapshot, findings[x.Key]), p => snapshot.IsInUse(p, environments[p.Uuid].SelectMany(e => e))),
                };
            })
            .OrderByDescending(x => x.Exploited > 0)
            .ThenByDescending(x => x.Urgent > 0)
            .ThenByDescending(x => x.Environments)
            .ThenByDescending(x => x.Vulnerabilities)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Component, StringComparer.Ordinal);
    }

    /// <returns>Null when the hub has no such finding.</returns>
    public static async Task<FindingDetail?> GetDetailAsync(DecisionReader reader, Snapshot snapshot, string vulnerability, string component, CancellationToken cancellationToken)
    {
        var key = new FindingKey(vulnerability, component);
        var findings = (snapshot.AllFindings ?? []).Where(x => FindingKey.Create(x) == key).ToList();
        if (findings.Count == 0)
        {
            // A link from before the CVE number was known. With two of them, nobody knows which one is meant
            List<string> now = Vulnerability.IsCve(vulnerability) ? [] : [.. (snapshot.AllFindings ?? []).Where(x => (x.Component.Key == component) && x.Vulnerability.Names.Contains(vulnerability, StringComparer.OrdinalIgnoreCase)).Select(x => x.Vulnerability.Id).Distinct(StringComparer.Ordinal)];
            return now.Count == 1 ? await GetDetailAsync(reader, snapshot, now[0], component, cancellationToken).ConfigureAwait(false) : null;
        }

        var history = await reader.GetHistoryAsync(component, cancellationToken).ConfigureAwait(false);
        // A build with an open record is open, also when another source has a record with a decision
        var groups = findings.GroupBy(x => x.Project, snapshot.GetGroup).ToDictionary(x => x.Key, x => x.Contains(FindingGroup.Open) ? FindingGroup.Open : x.Min());
        var newLook = findings.Where(snapshot.NeedsNewLook).Select(x => x.Project).ToHashSet();
        var projects = GetProjects(snapshot, findings);
        var records = findings.OrderByDescending(x => x.Vulnerability.GetRating().Severity).DistinctBy(GetSource).ToList();

        return new FindingDetail
        {
            Summary = Summarize(snapshot, key, findings, group: null),
            Builds = [.. snapshot.CreateLinks(projects).Select(x => new FindingBuild(x, groups[x.Id!.Value] == FindingGroup.Decided, groups[x.Id!.Value] == FindingGroup.FalseAlarm, groups[x.Id!.Value] == FindingGroup.Covered, newLook.Contains(x.Id!.Value), groups[x.Id!.Value] == FindingGroup.SetAside))],
            Evidence = [.. findings.Select(snapshot.GetEvidence).OfType<Evidence>().Distinct().Select(x => new FalseAlarmEvidence(x.Check, x.Text, x.Link, x.Plugin))],
            Decisions = [.. history.Where(x => findings.Exists(f => snapshot.IsAbout(x, f))).Select(x => CreateDecision(x, reader.Today, snapshot, findings)).OrderBy(x => x.State != DecisionState.Active)],
            IsKeptOpen = findings.Exists(snapshot.IsKeptOpen),
            IsKeptFromRule = findings.Exists(snapshot.IsKeptFromRule),
            OtherNames = [.. records.SelectMany(x => x.Vulnerability.Names).Where(x => (x != vulnerability) && !Vulnerability.IsCve(x)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal)],
            OtherVulnerabilities = [.. records.SelectMany(x => x.Vulnerability.Names).Where(x => (x != vulnerability) && Vulnerability.IsCve(x)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal)],
            Description = records.Select(x => x.Vulnerability.Description).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
            Containers = snapshot.CreateLinks(projects.Where(x => x.IsContainer).Concat(projects.Where(x => x.IsApplication).SelectMany(snapshot.GetContainers))),
            Applications = snapshot.CreateLinks(projects.Where(x => x.IsApplication)),
            Clusters = snapshot.CreateLinks(projects.Where(x => x.IsCluster)),
            Vms = snapshot.CreateLinks(projects.Where(x => x.IsVm)),
            Bundles = snapshot.CreateLinks(projects.SelectMany(snapshot.GetBundles).Where(x => x.IsActive)),
            Usage = GetUsage(snapshot, projects),
            Sources = [.. records.Select(x => new FindingSource
            {
                Plugin = x.Plugin ?? "",
                Source = x.Vulnerability.Source,
                Name = x.Vulnerability.Name,
                Rating = x.Vulnerability.GetRating(),
                Purl = x.Component.Purl,
                Analyzer = x.Analyzer,
                FoundAt = findings.Where(f => GetSource(f) == GetSource(x)).Min(f => f.FoundAt),
            })],
            NewestBuilds = [.. projects
                .DistinctBy(x => x.ProductKey)
                .OrderBy(x => x.IsContainer)
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .Select(x => GetNewestBuild(snapshot, x, vulnerability))],
        };
    }

    /// <summary>In which environments these builds are, and what contains them there.</summary>
    public static IReadOnlyList<UsageRow> GetUsage(Snapshot snapshot, IReadOnlyCollection<HubProject> projects) =>
        [.. snapshot.LeaveOutVms(projects.SelectMany(snapshot.GetEnvironments))
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(name =>
            {
                var here = projects.Where(x => snapshot.IsUsedIn(x, name)).ToList();
                var applications = here.Where(x => x.IsApplication).ToList();

                return new UsageRow
                {
                    Environment = name,
                    Applications = snapshot.CreateLinks(applications.Concat(here.Where(x => x.IsCluster || x.IsVm))),
                    Containers = snapshot.CreateLinks(here.Where(x => x.IsContainer).Concat(applications.SelectMany(snapshot.GetContainers).Where(x => snapshot.IsUsedIn(x, name)))),
                };
            })];

    private static (string? Plugin, string Source, string Name) GetSource(Finding finding) => (finding.Plugin, finding.Vulnerability.Source, finding.Vulnerability.Name);

    /// <param name="snapshot">The reading.</param>
    /// <param name="projects">The builds.</param>
    /// <param name="isInUse">Which of them count as in use. Null for all that are.</param>
    public static FindingUse GetUse(Snapshot snapshot, IReadOnlyCollection<HubProject> projects, Func<HubProject, bool>? isInUse = null) =>
        projects.Any(isInUse ?? snapshot.IsInUse) ? FindingUse.InUse : projects.Any(snapshot.IsNewest) ? FindingUse.Newest : FindingUse.Other;

    /// <summary>The applications and clusters in use, or the containers when there is no application. Those that are not in use only when nothing is.</summary>
    public static IReadOnlyList<ProductLink> GetProducts(Snapshot snapshot, IReadOnlyCollection<HubProject> projects, Func<HubProject, bool>? isInUse = null)
    {
        var used = projects.Where(isInUse ?? snapshot.IsInUse).ToList();
        var shown = used.Count > 0 ? used : [.. projects];
        var products = shown.Exists(x => x.IsApplication) ? shown.Where(x => !x.IsContainer) : shown;
        // A product has no page of its own, so its name opens the build in the most environments
        return [.. products
            .GroupBy(x => (x.IsCluster, x.IsVm, Name: x.IsCluster ? snapshot.CreateLink(x).ShortName : snapshot.CreateLink(x).ShortName.ToUpperInvariant()))
            .OrderBy(x => x.Key.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => (Name: snapshot.CreateLink(x.First()).ShortName, Build: x.OrderByDescending(p => snapshot.GetEnvironments(p).Count).ThenByDescending(snapshot.IsNewest).ThenByDescending(p => p.Version, StringComparer.OrdinalIgnoreCase).First()))
            .Select(x => new ProductLink(x.Name, x.Build.Uuid, x.Build.Version ?? "") { IsVm = x.Build.IsVm })];
    }

    public static NewestState Summarize(IReadOnlyCollection<bool?> newest) =>
        newest.Contains(null) ? NewestState.Unknown
        : newest.All(x => x == true) ? NewestState.Affected
        : newest.Contains(true) ? NewestState.Some
        : NewestState.Free;

    private static List<HubProject> GetProjects(Snapshot snapshot, IEnumerable<Finding> findings) => [.. findings.Select(x => snapshot.Find(x.Project)!).DistinctBy(x => x.Uuid)];

    private static FindingSummary Summarize(Snapshot snapshot, FindingKey key, IReadOnlyList<Finding> findings, FindingGroup? group)
    {
        var projects = GetProjects(snapshot, findings);
        var environments = findings.ToLookup(x => x.Project, x => snapshot.GetEnvironments(x, group).ToList());
        bool IsInUse(HubProject project) => snapshot.IsInUse(project, environments[project.Uuid].SelectMany(x => x));
        var newest = projects.DistinctBy(x => x.ProductKey).Select(x => GetNewestBuild(snapshot, x, key.Vulnerability).IsAffected).ToList();
        var worst = findings.MaxBy(x => (x.Vulnerability.GetRating().Severity, x.Vulnerability.GetRating().Score ?? 0))!;
        var rating = worst.Vulnerability.GetRating();
        var isExploited = findings.Any(snapshot.IsExploited);
        var groups = findings.Select(snapshot.GetGroup).ToHashSet();
        var likelihood = findings.Max(x => x.Vulnerability.Likelihood);
        // What is in these lists can be open in another environment, and is not shown for that
        IReadOnlyList<RuleMark> rules = group is FindingGroup.Covered or FindingGroup.Decided or FindingGroup.FalseAlarm ? [] : GetRules(snapshot, findings);

        return new FindingSummary
        {
            Vulnerability = key.Vulnerability,
            Component = key.Component,
            ComponentName = worst.Component.Name,
            ComponentVersion = worst.Component.Version,
            Rating = rating,
            IsExploited = isExploited,
            WasExploited = findings.Any(snapshot.WasExploited),
            Likelihood = likelihood,
            NeedsNewLook = findings.Any(snapshot.NeedsNewLook),
            IsUrgent = IsUrgent(snapshot, isExploited, likelihood, rating.Severity) || rules.Any(x => x.Effect == RuleEffect.Urgent),
            IsProbablyFalse = findings.Any(x => snapshot.GetEvidence(x) != null),
            IsFalseAlarm = groups.Contains(FindingGroup.FalseAlarm) && !groups.Contains(FindingGroup.Open),
            Rules = rules,
            Title = findings.Select(x => x.Vulnerability.Title).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
            Environments = snapshot.LeaveOutVms(environments.SelectMany(x => x).SelectMany(x => x)).Count,
            Products = GetProducts(snapshot, projects, IsInUse),
            Use = GetUse(snapshot, projects, IsInUse),
            Newest = Summarize(newest),
            Decisions = [.. findings.SelectMany(snapshot.GetDecisions).Select(x => new DecisionMark(x.Kind, x.EndsOn)).Distinct().OrderBy(x => x.EndsOn ?? DateOnly.MaxValue)],
            Exceptions = group is null or FindingGroup.Covered
                ? [.. findings.SelectMany(snapshot.GetExceptions).Select(x => new ExceptionCover(x.Product, x.Line, x.Name, x.Cause, ExceptionRules.GetLastDay(x))).Distinct().OrderBy(x => x.LastDay)]
                : [],
        };
    }

    /// <summary>The different ones that are urgent, by the same rules as in the lists.</summary>
    /// <param name="snapshot">The reading.</param>
    /// <param name="findings">The open ones of a build. Null when they are not known.</param>
    public static int? CountUrgent(Snapshot snapshot, IReadOnlyList<Finding>? findings) =>
        findings?.GroupBy(FindingKey.Create).Count(x =>
            IsUrgent(snapshot, x.Any(snapshot.IsExploited), x.Max(f => f.Vulnerability.Likelihood), x.Max(f => f.Vulnerability.GetRating().Severity)) || x.Any(f => snapshot.GetUrgentRules(f).Count > 0));

    private static bool IsUrgent(Snapshot snapshot, bool isExploited, double? likelihood, Severity severity) =>
        isExploited || (likelihood >= snapshot.Limits.UrgentLikelihood) || ((severity >= Severity.High) && (likelihood >= snapshot.Limits.SevereLikelihood));

    // What a person, a maker or an exception closed is closed, whatever a rule says. In each group only what the rules do there
    public static List<RuleMark> GetRules(Snapshot snapshot, IReadOnlyList<Finding> findings)
    {
        var groups = findings.ToLookup(snapshot.GetGroup);
        List<RuleMark> rules = [];
        rules.AddRange(groups[FindingGroup.Open].SelectMany(snapshot.GetUrgentRules).DistinctBy(x => x.Id).Select(x => new RuleMark(x.Name, x.Reason, RuleEffect.Urgent)));
        if ((snapshot.RuleMode != CheckMode.Off) && groups[snapshot.RuleMode == CheckMode.On ? FindingGroup.SetAside : FindingGroup.Open].Any(snapshot.MatchesLowRisk))
        {
            rules.Add(new RuleMark(Text.Rule(RuleKind.LowRisk), Text.RuleReason(RuleKind.LowRisk, snapshot.Limits.LowRiskPercent), RuleEffect.SetAside, snapshot.RuleMode == CheckMode.Count));
        }

        rules.AddRange(groups[FindingGroup.SetAside].SelectMany(snapshot.GetSetAsideRules).DistinctBy(x => x.Id).Select(x => new RuleMark(x.Name, x.Reason, RuleEffect.SetAside)));
        return rules;
    }

    private static List<ComponentBuild> GetBuilds(Snapshot snapshot, IReadOnlyList<Finding> findings, IReadOnlyList<FindingSummary> shown)
    {
        var found = findings.GroupBy(x => x.Project).ToDictionary(x => x.Key, x => x.Select(f => f.Vulnerability.Id).ToHashSet(StringComparer.Ordinal));
        return [.. snapshot.CreateLinks(found.Keys.Select(x => snapshot.Find(x)!)).Select(x => new ComponentBuild(x, [.. shown.Select(s => s.Vulnerability).Where(v => !found[x.Id!.Value].Contains(v))]))];
    }

    private static DecisionInfo CreateDecision(Decision decision, DateOnly today, Snapshot snapshot, IReadOnlyList<Finding> findings)
    {
        var about = findings.Where(x => snapshot.IsAbout(decision, x)).ToList();
        var covered = about.Where(x => snapshot.Covers(decision, x)).ToList();
        var isExploited = about.Exists(snapshot.IsExploited);
        var state = DecisionRules.GetState(decision, today);
        return CreateDecision(
            decision,
            state != DecisionState.Active ? state
                : (covered.Count > 0) && covered.TrueForAll(x => snapshot.IsReplaced(decision, x)) ? DecisionState.Replaced
                : DecisionRules.Counts(decision, isExploited) ? state
                : DecisionState.Reopened,
            !DecisionRules.KnowsAttackers(decision, isExploited));
    }

    private static DecisionInfo CreateDecision(Decision decision, DecisionState state, bool isFromBeforeAttackers) => new()
    {
        Id = decision.Id,
        Kind = decision.Kind,
        Scope = decision.Scope,
        State = state,
        IsFromBeforeAttackers = isFromBeforeAttackers,
        Product = decision.Product,
        Version = decision.Version,
        Reason = decision.Reason,
        EndsOn = decision.EndsOn,
        MadeBy = decision.MadeBy,
        MadeAt = decision.MadeAt,
        UndoneBy = decision.UndoneBy,
        UndoneAt = decision.UndoneAt,
    };

    private static NewestBuild GetNewestBuild(Snapshot snapshot, HubProject project, string vulnerability)
    {
        var newest = snapshot.GetNewest(project);
        bool? found = (newest is { IsActive: true }) && snapshot.AffectedBuilds.TryGetValue((newest.Uuid, vulnerability), out var isReal) ? isReal : null;

        return new NewestBuild
        {
            Name = project.Name,
            Kind = Snapshot.GetKind(project),
            Build = newest == null ? null : snapshot.CreateLink(newest),
            IsAffected = newest is not { IsActive: true } ? null
                : found == true ? true
                : snapshot.KnowsAllFindings(newest) ? false
                : null,
            IsFalseAlarm = found == false,
        };
    }
}
