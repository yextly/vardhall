namespace Yextly.Vardhall.Web.Client.Contracts;

public enum RuleEffect
{
    /// <summary>What matches is not urgent.</summary>
    SetAside,

    /// <summary>What matches is urgent, however low its severity is.</summary>
    Urgent,
}

/// <summary>All the versions of an application, a container or a cluster, or a VM.</summary>
public sealed record ProductName
{
    public required BuildKind Kind { get; init; }

    /// <summary>The full name, for a container with its registry.</summary>
    public required string Name { get; init; }
}

/// <summary>Everything that says what a rule does. What is not set asks nothing. An older hub refuses what it does not know here.</summary>
public sealed record RuleScope
{
    public required RuleEffect Effect { get; init; }

    /// <summary>Required to set aside, and refused to mark as urgent.</summary>
    public Severity? HighestSeverity { get; init; }

    /// <summary>In percent, as people write it. Only to set aside.</summary>
    public double? LikelihoodBelowPercent { get; init; }

    /// <summary>Only to mark as urgent.</summary>
    public Severity? LowestSeverity { get; init; }

    /// <summary>In percent. Only to mark as urgent.</summary>
    public double? LikelihoodFromPercent { get; init; }

    /// <summary>Such as deb or nuget.</summary>
    public IReadOnlyList<string>? ComponentTypes { get; init; }

    /// <summary>With * for any text and ? for one character.</summary>
    public IReadOnlyList<string>? ComponentNames { get; init; }

    public required bool IsEverywhere { get; init; }

    /// <summary>Only for these. Null for everywhere.</summary>
    public IReadOnlyList<ProductName>? Products { get; init; }

    /// <summary>It still counts on this day, in UTC. Null for no end.</summary>
    public DateOnly? LastDay { get; init; }
}

public sealed record OwnRuleRequest
{
    public required string Name { get; init; }

    public required string Reason { get; init; }

    public required RuleScope Scope { get; init; }

    /// <summary>The version that the person saw. Null for a new rule.</summary>
    public uint? Version { get; init; }
}

/// <summary>A rule that somebody wrote.</summary>
public sealed record OwnRuleInfo
{
    public required Guid Id { get; init; }

    /// <summary>Every change needs it, so nobody changes what somebody else changed since then.</summary>
    public required uint Version { get; init; }

    public required string Name { get; init; }

    public required string Reason { get; init; }

    /// <summary>Null when this version of Vardhall cannot use the rule. Then it matches nothing.</summary>
    public RuleScope? Scope { get; init; }

    /// <summary>What it does. Null when only a newer version knows it.</summary>
    public CheckMode? Mode { get; init; }

    /// <summary>It is on, or can be, when only a newer version knows what it does. Only an administrator changes or deletes it.</summary>
    public bool IsOn { get; init; }

    /// <summary>The file that decides about it, so nobody can change it on the page. Null when a person wrote it.</summary>
    public string? File { get; init; }

    /// <summary>How many other rules would set aside without this one, which is on and marks them as urgent. Null when nobody can say it.</summary>
    public int? Protects { get; init; }

    /// <summary>Its last day is over, so it matches nothing.</summary>
    public bool HasEnded { get; init; }

    /// <summary>Null when it cannot be used or has ended.</summary>
    public RuleCounts? Counts { get; init; }

    public required string ChangedBy { get; init; }

    public required DateTimeOffset ChangedAt { get; init; }
}

/// <param name="Mode">What it does from now on. A request without it is refused.</param>
/// <param name="Version">The one that the person saw.</param>
public sealed record OwnRuleChange(CheckMode? Mode, uint? Version);

/// <summary>What a rule matches now.</summary>
/// <param name="Matching">Null when nobody can say it, because an answer is missing or too old, or because another rule cannot be used.</param>
/// <param name="MatchingInUse">Those of them that an environment uses.</param>
/// <param name="MissingValues">How many it could be about, and a value is not known or a source did not look at the build.</param>
/// <param name="Examples">Some of them.</param>
public sealed record RuleCounts(int? Matching, int? MatchingInUse, int MissingValues, IReadOnlyList<RuleExample> Examples);

/// <param name="Vulnerability">Its number.</param>
/// <param name="Component">The key of the component.</param>
public sealed record RuleExample(string Vulnerability, string Component);

/// <summary>What the import of a file did.</summary>
/// <param name="Added">How many are new.</param>
/// <param name="Existing">How many were there already, the same in everything.</param>
public sealed record RuleImport(int Added, int Existing);
