namespace Yextly.Vardhall.Web.Client.Contracts;

public enum FindingUse
{
    /// <summary>In a build that an environment uses, or in a VM that runs.</summary>
    InUse,

    /// <summary>Not in use, but in the newest build of something.</summary>
    Newest,

    /// <summary>Only in other active builds.</summary>
    Other,
}

public enum NewestState
{
    /// <summary>There is no newest build, or it has no SBOM.</summary>
    Unknown,
    Free,
    Some,
    Affected,
}

public sealed record FindingList
{
    /// <summary>How many there are for each use, with the other filters applied. Null when the findings could not be read.</summary>
    public required IReadOnlyDictionary<FindingUse, int>? Counts { get; init; }

    /// <summary>How many there are of each severity, with the other filters applied. One that is missing has none.</summary>
    public IReadOnlyDictionary<Severity, int> Severities { get; init; } = new Dictionary<Severity, int>();

    public required IReadOnlyList<FindingSummary> Items { get; init; }

    /// <summary>The same by component, when somebody asked for that. Then there are no items.</summary>
    public IReadOnlyList<ComponentSummary>? Components { get; init; }

    /// <summary>How many components match all the filters. More than the list when it is cut.</summary>
    public int TotalComponents { get; init; }

    /// <summary>The builds with these vulnerabilities, when somebody asked for one component.</summary>
    public IReadOnlyList<ComponentBuild> Builds { get; init; } = [];

    /// <summary>How many are urgent, with the other filters applied.</summary>
    public int Urgent { get; init; }

    /// <summary>How many have no likelihood, with the other filters applied. They can be urgent, and nobody knows it.</summary>
    public int WithoutLikelihood { get; init; }

    /// <summary>How many match all the filters. More than the items when the list is cut.</summary>
    public required int Total { get; init; }

    /// <summary>Whether some of these builds were not looked at by every source, so there can be more than this. False when nothing is known at all.</summary>
    public bool CanBeMore { get; init; }

    /// <summary>How many findings with a decision match the same filters.</summary>
    public int Decided { get; init; }

    /// <summary>How many of them somebody should look at again.</summary>
    public int NeedNewLook { get; init; }

    /// <summary>How many false alarms match the same filters.</summary>
    public int FalseAlarms { get; init; }

    /// <summary>How many that an exception covers match the same filters.</summary>
    public int Covered { get; init; }

    /// <summary>How many that a rule sets aside match the same filters.</summary>
    public int SetAside { get; init; }

    /// <summary>How many of the open ones the rule for low risk would set aside. Null when it does not only count. While a source is missing, only a list of them says that nobody knows it.</summary>
    public int? WouldSetAside { get; init; }
}

/// <summary>One version of a component with its vulnerabilities. One update can remove all of them.</summary>
public sealed record ComponentSummary
{
    /// <summary>Identifies it.</summary>
    public required string Component { get; init; }

    public required string Name { get; init; }

    public string? Version { get; init; }

    /// <summary>How many of its vulnerabilities match the filters.</summary>
    public required int Vulnerabilities { get; init; }

    public required int Urgent { get; init; }

    /// <summary>How many of them attackers are known to use.</summary>
    public required int Exploited { get; init; }

    public required Rating Worst { get; init; }

    public required int Environments { get; init; }

    public required IReadOnlyList<ProductLink> Products { get; init; }
}

/// <summary>One vulnerability in one version of a component.</summary>
public sealed record FindingSummary
{
    public required string Vulnerability { get; init; }

    /// <summary>Together with the vulnerability it identifies the finding.</summary>
    public required string Component { get; init; }

    public required string ComponentName { get; init; }

    public string? ComponentVersion { get; init; }

    public required Rating Rating { get; init; }

    /// <summary>Attackers are known to use it. False also when nobody says.</summary>
    public bool IsExploited { get; init; }

    /// <summary>Attackers used it once, also when nobody says it any more. It needs a decision of its own.</summary>
    public bool WasExploited { get; init; }

    /// <summary>How likely it is that somebody uses it in the next 30 days, from 0 to 1. Null when there is no value.</summary>
    public double? Likelihood { get; init; }

    /// <summary>To look at before the others, because of the two above, or because a rule says so.</summary>
    public bool IsUrgent { get; init; }

    /// <summary>Somebody decided about it before attackers used it, and the decision still counts.</summary>
    public bool NeedsNewLook { get; init; }

    /// <summary>A maker proves that it is a false alarm in one of these builds. It can still be open, and then a person can confirm it.</summary>
    public bool IsProbablyFalse { get; init; }

    /// <summary>It is not open in any of these builds, because of such a proof.</summary>
    public bool IsFalseAlarm { get; init; }

    /// <summary>The rules that set it aside or mark it as urgent in one of these builds.</summary>
    public IReadOnlyList<RuleMark> Rules { get; init; } = [];

    public string? Title { get; init; }

    public required int Environments { get; init; }

    /// <summary>The names of the applications that contain it, or of the containers when there is no application.</summary>
    public required IReadOnlyList<ProductLink> Products { get; init; }

    public required FindingUse Use { get; init; }

    /// <summary>Whether the newest builds of the same products still have the vulnerability.</summary>
    public required NewestState Newest { get; init; }

    /// <summary>What was decided for these builds. Empty for an open finding.</summary>
    public IReadOnlyList<DecisionMark> Decisions { get; init; } = [];

    /// <summary>The exceptions that cover it. Empty in the list of the open ones.</summary>
    public IReadOnlyList<ExceptionCover> Exceptions { get; init; } = [];
}

public sealed record FindingDetail
{
    public required FindingSummary Summary { get; init; }

    /// <summary>Its other numbers.</summary>
    public required IReadOnlyList<string> OtherNames { get; init; }

    /// <summary>The CVE numbers of other vulnerabilities that one of the sources names together with this one.</summary>
    public IReadOnlyList<string> OtherVulnerabilities { get; init; } = [];

    public string? Description { get; init; }

    public required IReadOnlyList<BuildLink> Containers { get; init; }

    public required IReadOnlyList<BuildLink> Applications { get; init; }

    /// <summary>The clusters that have it in Kubernetes itself or on their nodes.</summary>
    public IReadOnlyList<BuildLink> Clusters { get; init; } = [];

    public IReadOnlyList<BuildLink> Vms { get; init; } = [];

    public required IReadOnlyList<BuildLink> Bundles { get; init; }

    public required IReadOnlyList<UsageRow> Usage { get; init; }

    public required IReadOnlyList<FindingSource> Sources { get; init; }

    public required IReadOnlyList<NewestBuild> NewestBuilds { get; init; }

    /// <summary>The active builds that have it themselves.</summary>
    public IReadOnlyList<FindingBuild> Builds { get; init; } = [];

    /// <summary>Why it is a false alarm, also when it stays open. Empty when nothing says that it is one.</summary>
    public IReadOnlyList<FalseAlarmEvidence> Evidence { get; init; } = [];

    /// <summary>No source says any more that attackers use it, and it is open because they did.</summary>
    public bool IsKeptOpen { get; init; }

    /// <summary>The same, but only the rule respects it, because nobody decided about it.</summary>
    public bool IsKeptFromRule { get; init; }

    /// <summary>The ones that count first.</summary>
    public IReadOnlyList<DecisionInfo> Decisions { get; init; } = [];
}

public sealed record FindingSource
{
    /// <summary>The name of the plugin that reported it.</summary>
    public required string Plugin { get; init; }

    public required string Source { get; init; }

    public required string Name { get; init; }

    public required Rating Rating { get; init; }

    public string? Purl { get; init; }

    public string? Analyzer { get; init; }

    public DateTimeOffset? FoundAt { get; init; }
}

public sealed record NewestBuild
{
    public required string Name { get; init; }

    public required BuildKind Kind { get; init; }

    /// <summary>Null when no build is marked as the newest.</summary>
    public BuildLink? Build { get; init; }

    /// <summary>Null when that is not known.</summary>
    public bool? IsAffected { get; init; }

    /// <summary>A source reports it there, and the maker proves that wrong.</summary>
    public bool IsFalseAlarm { get; init; }
}

/// <summary>A build with vulnerabilities of one component.</summary>
/// <param name="Build">The build.</param>
/// <param name="Without">The ones in the list that it does not have. A source did not always look at every build.</param>
public sealed record ComponentBuild(BuildLink Build, IReadOnlyList<string> Without);
