using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Web.Client;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Limits;

/// <summary>All the limits of this version. This is the only place in the code with their defaults and ranges.</summary>
internal static class LimitCatalog
{
    public static IReadOnlyList<LimitDefinition> All { get; } =
    [
        new() { Name = LimitNames.Expiry, Unit = LimitUnit.Days, Default = 30, Minimum = 7, Maximum = 365 },
        new() { Name = LimitNames.ExpiryWarning, Unit = LimitUnit.Days, Default = 7, Minimum = 1, Maximum = 30, IsLowerLessStrict = true },
        new() { Name = LimitNames.SupportDataAge, Unit = LimitUnit.Days, Default = 30, Minimum = 1, Maximum = 365 },
        new() { Name = LimitNames.SupportEndsSoon, Unit = LimitUnit.Days, Default = 90, Minimum = 1, Maximum = 730, IsLowerLessStrict = true },
        new() { Name = LimitNames.ShortSbom, Unit = LimitUnit.Percent, Default = 50, Minimum = 10, Maximum = 90 },
        // A plugin that is asked without an age uses the same default
        new() { Name = LimitNames.FixesAge, Unit = LimitUnit.Days, Default = FixesAge.Default.Days, Minimum = 1, Maximum = 30 },
        new() { Name = LimitNames.RuleSourceAge, Unit = LimitUnit.Days, Default = 7, Minimum = 1, Maximum = 30 },
        new() { Name = LimitNames.UrgentLikelihood, Unit = LimitUnit.Percent, HasDecimals = true, Default = 10, Minimum = 0.1m, Maximum = RuleChecks.HighestUrgentPercent },
        new() { Name = LimitNames.SevereLikelihood, Unit = LimitUnit.Percent, HasDecimals = true, Default = 1, Minimum = 0.1m, Maximum = 10 },
        new() { Name = LimitNames.LowRiskLikelihood, Unit = LimitUnit.Percent, HasDecimals = true, Default = 1, Minimum = 0.1m, Maximum = 10 },
        new() { Name = LimitNames.AcceptedRisk, Unit = LimitUnit.Months, Default = 12, Minimum = 1, Maximum = 24 },
        new() { Name = LimitNames.ExceptionReview, Unit = LimitUnit.Months, Default = 12, Minimum = 1, Maximum = 24 },
        // Only shorter than before, so nobody can make a stolen key useful for longer
        new() { Name = LimitNames.Key, Unit = LimitUnit.Months, Default = 12, Minimum = 1, Maximum = 12 },
    ];

    /// <summary>The limits that have to fit together.</summary>
    public static IReadOnlyList<LimitGroup> Groups { get; } =
    [
        // A rule could otherwise set aside something urgent
        new(LimitNames.UrgentLikelihood, [LimitNames.SevereLikelihood, LimitNames.LowRiskLikelihood], CanBeEqual: true, "the likelihoods"),
        // Everything would otherwise be announced at once
        new(LimitNames.Expiry, [LimitNames.ExpiryWarning], CanBeEqual: false, "the expiry and its warning"),
    ];

    /// <returns>Null when it can have any value.</returns>
    public static LimitGroup? FindGroup(string name) => Groups.FirstOrDefault(x => x.Contains(name));

    /// <summary>Whether some limits do not fit together.</summary>
    /// <param name="getValue">What each limit is, or would be.</param>
    /// <returns>Which ones, for people. Null when they fit.</returns>
    public static string? FindConflict(Func<string, decimal> getValue)
    {
        ArgumentNullException.ThrowIfNull(getValue);

        return Groups.Select(x => x.FindConflict(getValue)).FirstOrDefault(x => x != null);
    }

    /// <returns>Null when this version has no such limit.</returns>
    public static LimitDefinition? Find(string name) => All.FirstOrDefault(x => x.Name == name);
}
