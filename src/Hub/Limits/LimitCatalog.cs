using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Web.Client;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Limits;

/// <summary>All the limits of this version. This is the only place in the code with their defaults and ranges.</summary>
internal static class LimitCatalog
{
    public static IReadOnlyList<LimitDefinition> All { get; } =
    [
        new() { Name = LimitNames.EnvironmentAge, Unit = LimitUnit.Days, Default = 30, Minimum = 1, Maximum = 365 },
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

    /// <summary>Those that cannot be higher than <see cref="LimitNames.UrgentLikelihood"/>. A rule could otherwise set aside something urgent.</summary>
    public static IReadOnlyList<string> BelowUrgent { get; } = [LimitNames.SevereLikelihood, LimitNames.LowRiskLikelihood];

    /// <summary>Whether it has to fit to the others.</summary>
    public static bool IsLikelihood(string name) => (name == LimitNames.UrgentLikelihood) || BelowUrgent.Contains(name);

    /// <summary>Whether the likelihoods do not fit together.</summary>
    /// <param name="getValue">What each limit is, or would be.</param>
    /// <returns>Which ones, for people. Null when they fit.</returns>
    public static string? FindConflict(Func<string, decimal> getValue)
    {
        ArgumentNullException.ThrowIfNull(getValue);

        var urgent = getValue(LimitNames.UrgentLikelihood);
        return BelowUrgent.FirstOrDefault(x => getValue(x) > urgent) is { } name
            ? $"{name} would be {LimitDefinition.Write(getValue(name))}, and {LimitNames.UrgentLikelihood} {LimitDefinition.Write(urgent)}. The first one cannot be higher than the second one."
            : null;
    }

    /// <returns>Null when this version has no such limit.</returns>
    public static LimitDefinition? Find(string name) => All.FirstOrDefault(x => x.Name == name);
}
