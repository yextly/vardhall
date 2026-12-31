namespace Yextly.Vardhall.Web.Client.Contracts;

public sealed record Overview
{
    /// <summary>The open findings in builds that an environment uses, and in VMs that run. Null when the findings could not be read.</summary>
    public required int? FindingsInUse { get; init; }

    /// <summary>How many of them are urgent. Null when the findings could not be read.</summary>
    public int? UrgentInUse { get; init; }

    /// <summary>How many of the others have no likelihood. They can be urgent, and nobody knows it. Null when the findings could not be read.</summary>
    public int? WithoutLikelihoodInUse { get; init; }

    /// <summary>Whether something in use was not looked at by every source, so there can be more than this. False when nothing is known at all.</summary>
    public bool CanBeMore { get; init; }

    /// <summary>The findings in use that somebody decided about. They are not in the number above.</summary>
    public int DecidedInUse { get; init; }

    /// <summary>The ones of them that somebody should look at again, because attackers use them since the decision.</summary>
    public int NeedNewLookInUse { get; init; }

    /// <summary>The false alarms in use. They are not in the number above either.</summary>
    public int FalseAlarmsInUse { get; init; }

    /// <summary>The ones in use that an exception covers. They are not in the first number either.</summary>
    public int CoveredInUse { get; init; }

    /// <summary>The ones in use that a rule sets aside. They are not in the first number either.</summary>
    public int SetAsideInUse { get; init; }

    /// <summary>The ones in the most environments.</summary>
    public required IReadOnlyList<FindingSummary> Top { get; init; }

    public required int Environments { get; init; }

    /// <summary>The ones where a report ends soon.</summary>
    public IReadOnlyList<string> EndingEnvironments { get; init; } = [];

    /// <summary>The ones where a report is over, so something else can run there now.</summary>
    public IReadOnlyList<string> OverEnvironments { get; init; } = [];

    /// <summary>The same two for what runs on VMs.</summary>
    public IReadOnlyList<string> EndingVms { get; init; } = [];

    public IReadOnlyList<string> OverVms { get; init; } = [];

    /// <summary>All the VMs that are checked or run somewhere.</summary>
    public int Vms { get; init; }

    /// <summary>The ones of them with an old SBOM, so nobody knows what is installed there now.</summary>
    public IReadOnlyList<string> OldVms { get; init; } = [];

    /// <summary>The active builds that end soon.</summary>
    public int EndingBuilds { get; init; }

    /// <summary>The active builds whose time is over.</summary>
    public int OverBuilds { get; init; }

    /// <summary>When the first of all that end soon does.</summary>
    public DateTimeOffset? NextEnd { get; init; }

    /// <summary>For how many of them nobody knows how old the data are.</summary>
    public int EnvironmentsOfUnknownAge { get; init; }

    public required int BuildsInUse { get; init; }

    public required int ActiveBuilds { get; init; }

    public required int ObsoleteBuilds { get; init; }

    public required int ImportedInLastDay { get; init; }

    /// <summary>Entries that a failed upload left behind.</summary>
    public required IReadOnlyList<string> EmptyEntries { get; init; }

    /// <summary>How many builds the bundles list or the environments run, and the hub has no SBOM for.</summary>
    public required int MissingTotal { get; init; }

    /// <summary>The first of them, those in the most environments before the others.</summary>
    public required IReadOnlyList<MissingBuild> Missing { get; init; }

    /// <summary>The different component versions in use that no source can check. Null when that could not be read.</summary>
    public required int? NotCheckedComponents { get; init; }

    /// <summary>The different component versions in use without a package name. Null when that could not be read.</summary>
    public required int? NotIdentifiedComponents { get; init; }
}

public sealed record MissingBuild
{
    public required BuildLink Build { get; init; }

    public required IReadOnlyList<BuildLink> Bundles { get; init; }

    /// <summary>The containers whose own upload says that it is inside.</summary>
    public IReadOnlyList<BuildLink> Containers { get; init; } = [];

    /// <summary>Where it runs, or the containers that ship it.</summary>
    public required IReadOnlyList<string> Environments { get; init; }
}
