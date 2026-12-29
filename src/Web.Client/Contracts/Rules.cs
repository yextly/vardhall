namespace Yextly.Vardhall.Web.Client.Contracts;

/// <summary>What sets vulnerabilities aside without a person looking at each one.</summary>
public enum RuleKind
{
    /// <summary>Low or medium, with a likelihood below <see cref="LimitNames.LowRiskLikelihood"/>, and not used by attackers.</summary>
    LowRisk,
}

/// <param name="Rule">Which one.</param>
/// <param name="Mode">What it does now.</param>
/// <param name="Matching">How many it sets aside, or would set aside while it only counts. Null while it is off, while an answer is missing or too old, and while a rule that is on cannot be used.</param>
/// <param name="MatchingInUse">Those of them that an environment uses.</param>
/// <param name="ChangedBy">Who set it last. Null when nobody ever did.</param>
/// <param name="ChangedAt">When that was.</param>
public sealed record RuleStatus(RuleKind Rule, CheckMode Mode, int? Matching, int? MatchingInUse, string? ChangedBy, DateTimeOffset? ChangedAt)
{
    /// <summary>How many of low or medium severity stay open only because a source does not say enough, or did not look at the build.</summary>
    public int MissingValues { get; init; }
}

/// <param name="Mode">What it does from now on. A request without it is refused.</param>
public sealed record RuleChange(CheckMode? Mode);

/// <summary>A rule that does something with a vulnerability, or would do it while it only counts.</summary>
/// <param name="Name">As on the page of the rules.</param>
/// <param name="Reason">Why somebody wrote it.</param>
/// <param name="Effect">What it does.</param>
/// <param name="OnlyCounts">Then nothing changes.</param>
public sealed record RuleMark(string Name, string Reason, RuleEffect Effect, bool OnlyCounts = false);
