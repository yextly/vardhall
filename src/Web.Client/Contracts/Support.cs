namespace Yextly.Vardhall.Web.Client.Contracts;

/// <summary>What needs attention is first.</summary>
public enum SupportState
{
    Ended,

    /// <summary>Within the days of <see cref="LimitNames.SupportEndsSoon"/>.</summary>
    EndsSoon,

    /// <summary>The product has published dates, but not for this version.</summary>
    NotKnown,

    /// <summary>Also when no end is announced.</summary>
    Supported,
}

/// <param name="LastDay">Null when it is not known, or not decided yet.</param>
/// <param name="HasEnded">Only counts without a day.</param>
public sealed record SupportPeriod(DateOnly? LastDay, bool HasEnded);

public sealed record SupportList
{
    /// <summary>How many there are in each state, for these builds, without the tolerated ones. Null when no support dates are known.</summary>
    public required IReadOnlyDictionary<SupportState, int>? Counts { get; init; }

    /// <summary>How many have ended or end soon, and have to stay.</summary>
    public int Tolerated { get; init; }

    public required IReadOnlyList<SupportSummary> Items { get; init; }

    /// <summary>How many match all the filters. More than the items when the list is cut.</summary>
    public required int Total { get; init; }

    /// <summary>The different components that nobody publishes dates for.</summary>
    public required int NotCovered { get; init; }

    /// <summary>The different packages that their operating system looks after.</summary>
    public required int FromDistribution { get; init; }

    /// <summary>When the oldest of the published dates were confirmed. Null when there are only own ones.</summary>
    public DateTimeOffset? DatesFrom { get; init; }
}

/// <summary>One release line of one product, such as .NET 8.</summary>
public sealed record SupportSummary
{
    public required string Product { get; init; }

    /// <summary>Null when the product has no line for this version.</summary>
    public string? Line { get; init; }

    public required string Name { get; init; }

    /// <summary>What the SBOMs say.</summary>
    public required IReadOnlyList<string> Versions { get; init; }

    public required SupportState State { get; init; }

    /// <summary>Set when an exception counts for all the environments of this entry. The others are in an entry of their own.</summary>
    public ExceptionMark? Tolerated { get; init; }

    /// <summary>The last day of security fixes for everybody. Null when it is not known, or not decided yet.</summary>
    public DateOnly? LastDay { get; init; }

    /// <summary>The name of the source that says it. Null when it is the list of the user, or nobody says anything.</summary>
    public string? Source { get; init; }

    /// <summary>The last day of the support that has to be bought or turned on.</summary>
    public DateOnly? ExtendedLastDay { get; init; }

    /// <summary>Where the maker says how long versions are supported. Null when nobody knows it.</summary>
    public string? PolicyLink { get; init; }

    /// <summary>The page of the source about the product.</summary>
    public string? SourceLink { get; init; }

    public required int Environments { get; init; }

    /// <summary>The names of the applications that contain it, or of the containers when there is no application.</summary>
    public required IReadOnlyList<ProductLink> Products { get; init; }

    public required FindingUse Use { get; init; }

    /// <summary>Whether the newest builds of the same products still have this line.</summary>
    public required NewestState Newest { get; init; }
}

public sealed record SupportDetail
{
    public required SupportSummary Summary { get; init; }

    /// <summary>Fixes of every kind. Null when nobody says it.</summary>
    public SupportPeriod? Active { get; init; }

    /// <summary>The support that has to be bought or turned on. Null when none is known.</summary>
    public SupportPeriod? Extended { get; init; }

    /// <summary>The dates come from the list of the user.</summary>
    public required bool IsOwn { get; init; }

    /// <summary>The newest version of the line. Null when it is not known.</summary>
    public string? LatestVersion { get; init; }

    /// <summary>The release notes of that version.</summary>
    public string? NotesLink { get; init; }

    /// <summary>The line of the same product that is supported the longest. Null when this one is supported, or there is none.</summary>
    public SupportSuccessor? Successor { get; init; }

    public required IReadOnlyList<SupportComponent> Components { get; init; }

    public required IReadOnlyList<BuildLink> Containers { get; init; }

    public required IReadOnlyList<BuildLink> Applications { get; init; }

    /// <summary>The clusters that have it in Kubernetes itself or on their nodes.</summary>
    public IReadOnlyList<BuildLink> Clusters { get; init; } = [];

    public IReadOnlyList<BuildLink> Vms { get; init; } = [];

    /// <summary>Whether a build that has it runs on a VM.</summary>
    public bool OnVms { get; init; }

    public required IReadOnlyList<BuildLink> Bundles { get; init; }

    public required IReadOnlyList<UsageRow> Usage { get; init; }

    public required IReadOnlyList<NewestBuild> NewestBuilds { get; init; }

    /// <summary>The ones that count first.</summary>
    public IReadOnlyList<ExceptionInfo> Exceptions { get; init; } = [];

    /// <summary>The environments that run it where exceptions cover all of it.</summary>
    public IReadOnlyList<string> ToleratedIn { get; init; } = [];

    /// <summary>The environments that have an exception and are still open, because a VM there is also in another environment without one.</summary>
    public IReadOnlyList<string> NotEnoughIn { get; init; } = [];

    /// <summary>Null when they are not known, or there are too many to look them up.</summary>
    public IReadOnlyList<ContainingFile>? Files { get; init; }
}

/// <param name="Name">Of the product with its line.</param>
/// <param name="LastDay">Null when no end is announced.</param>
public sealed record SupportSuccessor(string Name, DateOnly? LastDay);

/// <summary>A file that contains the component, such as a program with a library inside.</summary>
public sealed record ContainingFile(string Path, IReadOnlyList<BuildLink> Builds);

public sealed record SupportComponent(string Name, string Version, string? Purl);

/// <summary>For the page of a build.</summary>
public sealed record BuildSupport
{
    public required IReadOnlyList<BuildSupportRow> Rows { get; init; }

    public required int NotCovered { get; init; }
}

public sealed record BuildSupportRow
{
    public required string Product { get; init; }

    public string? Line { get; init; }

    public required string Name { get; init; }

    public required string Version { get; init; }

    public required SupportState State { get; init; }

    public DateOnly? LastDay { get; init; }

    /// <summary>Set when an exception counts in every environment that runs the build.</summary>
    public ExceptionMark? Tolerated { get; init; }

    /// <summary>The environments without an exception, when others have one.</summary>
    public IReadOnlyList<string> OpenIn { get; init; } = [];

    /// <summary>It is tolerated where the newest build runs, but the next delivery would bring it to others.</summary>
    public bool IsOpenForNext { get; init; }

    public string? PolicyLink { get; init; }

    public string? SourceLink { get; init; }
}
