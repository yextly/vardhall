namespace Yextly.Vardhall.Web.Client.Contracts;

/// <summary>What sets vulnerabilities aside without a person looking at each one.</summary>
public enum RuleKind
{
    /// <summary>Low or medium, with a likelihood below 1 %, and not used by attackers.</summary>
    LowRisk,
}

/// <param name="Rule">Which one.</param>
/// <param name="Mode">What it does now.</param>
/// <param name="Matching">How many it sets aside, or would set aside while it only counts. Null while it is off, while a source never answered, and while one cannot be reached and its last answer is too old.</param>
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
