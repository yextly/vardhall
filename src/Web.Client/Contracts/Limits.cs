namespace Yextly.Vardhall.Web.Client.Contracts;

/// <summary>The names of the limits that an instance can set. The wiki and the audit log use them too.</summary>
public static class LimitNames
{
    /// <summary>For so long a build or a report of what runs somewhere counts, unless somebody renews it.</summary>
    public const string Expiry = "expiry-days";

    /// <summary>For so long the pages announce it before.</summary>
    public const string ExpiryWarning = "expiry-warning-days";

    /// <summary>Older support dates get a warning.</summary>
    public const string SupportDataAge = "support-data-age-days";

    /// <summary>So long before its last day, the support ends soon.</summary>
    public const string SupportEndsSoon = "support-ends-soon-days";

    /// <summary>With this many fewer components than before, an SBOM can be incomplete.</summary>
    public const string ShortSbom = "short-sbom-percent";

    public const string FixesAge = "fixes-age-days";

    public const string RuleSourceAge = "rule-source-age-days";

    public const string UrgentLikelihood = "urgent-likelihood-percent";

    /// <summary>For what is high or critical.</summary>
    public const string SevereLikelihood = "urgent-likelihood-severe-percent";

    /// <summary>For the rule "low risk".</summary>
    public const string LowRiskLikelihood = "low-risk-likelihood-percent";

    /// <summary>The last day of an accepted risk, from today.</summary>
    public const string AcceptedRisk = "accepted-risk-months";

    /// <summary>The next review of an exception, from today.</summary>
    public const string ExceptionReview = "exception-review-months";

    /// <summary>The end of a new key, from today.</summary>
    public const string Key = "key-months";
}

public enum LimitUnit
{
    Days,
    Percent,
    Months,
}

/// <summary>A number at which Vardhall changes what it says or allows.</summary>
public sealed record LimitInfo
{
    /// <summary>One of <see cref="LimitNames"/>.</summary>
    public required string Name { get; init; }

    public required LimitUnit Unit { get; init; }

    /// <summary>What counts now.</summary>
    public required decimal Value { get; init; }

    public required decimal Default { get; init; }

    public required decimal Minimum { get; init; }

    public required decimal Maximum { get; init; }

    /// <summary>A lower value warns later, hides more or allows more. For the others, a higher one does.</summary>
    public bool IsLowerLessStrict { get; init; }

    /// <summary>A value is stored that this version does not accept, so the default counts.</summary>
    public bool IsIgnored { get; init; }

    /// <summary>Who set it last. Null while it has its default.</summary>
    public string? ChangedBy { get; init; }

    public DateTimeOffset? ChangedAt { get; init; }

    /// <summary>Whether Vardhall would hide more, warn later or allow more with a value than with the default.</summary>
    public bool IsLessStrict(decimal value) => IsLowerLessStrict ? value < Default : value > Default;
}

/// <param name="Version">Which values these are. A change has to name it, so nobody overwrites what somebody else just changed.</param>
/// <param name="Limits">All that work in this version.</param>
public sealed record LimitList(string Version, IReadOnlyList<LimitInfo> Limits);

/// <param name="Version">Of the list that the person has seen.</param>
/// <param name="Limits">The new values, by the name of the limit. The others stay as they are.</param>
public sealed record LimitChange(string Version, IReadOnlyDictionary<string, decimal> Limits);
