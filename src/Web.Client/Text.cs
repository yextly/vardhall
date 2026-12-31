using System.Globalization;
using System.Text.RegularExpressions;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Web.Client;

/// <summary>How the pages write numbers, times and addresses.</summary>
public static partial class Text
{
    public const string NotKnown = "Not known";

    public static string Number(int value) => value.ToString("N0", CultureInfo.InvariantCulture);

    public static string Number(int? value) => value is { } number ? Number(number) : NotKnown;

    public static string Count(int value, string singular, string? plural = null) => $"{Number(value)} {(value == 1 ? singular : plural ?? $"{singular}s")}";

    /// <summary>Finds the times in a text of the host, which writes them as "2026-01-01 12:00 UTC".</summary>
    /// <returns>The parts in their order. A part with a time is that time.</returns>
    public static IEnumerable<(string Text, DateTimeOffset? Time)> SplitTimes(string value)
    {
        var end = 0;
        foreach (Match match in UtcTime().Matches(value))
        {
            if (DateTimeOffset.TryParseExact(match.Groups[1].Value, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time))
            {
                yield return (value[end..match.Index], null);
                yield return (match.Value, time);
                end = match.Index + match.Length;
            }
        }

        yield return (value[end..], null);
    }

    [GeneratedRegex(@"\b([0-9]{4}-[0-9]{2}-[0-9]{2} [0-9]{2}:[0-9]{2}) UTC\b", RegexOptions.CultureInvariant)]
    private static partial Regex UtcTime();

    /// <summary>A time zone with its difference to UTC at a moment. It can be another one in summer.</summary>
    public static string Zone(DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var offset = zone.GetUtcOffset(now);
        return $"{zone.Id}, now UTC{(offset < TimeSpan.Zero ? "-" : "+")}{offset.ToString("hh\\:mm", CultureInfo.InvariantCulture)}";
    }

    /// <summary>When a day of UTC begins, for the reader.</summary>
    public static DateTimeOffset StartOf(DateOnly day) => new(day, TimeOnly.MinValue, TimeSpan.Zero);

    /// <summary>How far away a day is. Days are never moved to another time zone.</summary>
    public static string Distance(DateOnly day, DateOnly today)
    {
        var days = day.DayNumber - today.DayNumber;
        var count = Math.Abs(days) switch
        {
            0 => null,
            < 90 and var near => Count(near, "day"),
            < 730 and var far => Count(far / 30, "month"),
            var far => Count(far / 365, "year"),
        };
        return count == null ? "Today" : days < 0 ? $"{count} ago" : $"In {count}";
    }

    public static string Rating(Rating rating)
    {
        ArgumentNullException.ThrowIfNull(rating);
        var score = rating.Score?.ToString(" 0.0", CultureInfo.InvariantCulture);
        return rating.Severity == Severity.Unassigned ? $"Severity not known{score}" : $"{rating.Severity}{score}";
    }

    /// <param name="value">From 0 to 1.</param>
    public static string Likelihood(double value) => value < 0.001 ? "under 0.1\u00a0%" : $"{(value * 100).ToString(value < 0.1 ? "0.0" : "0", CultureInfo.InvariantCulture)}\u00a0%";

    public static string Day(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <param name="state">The state of a release line.</param>
    /// <param name="day">The last day with support. Null when it is not known, or not decided yet.</param>
    public static string State(SupportState state, DateOnly? day) => state switch
    {
        SupportState.Ended => day is { } last ? $"Ended {Day(last)}" : "Discontinued",
        SupportState.EndsSoon => day is { } last ? $"Ends {Day(last)}" : "Ends soon",
        SupportState.Supported => day is { } last ? $"Supported until {Day(last)}" : "Supported",
        _ => NotKnown,
    };

    /// <summary>Without a last day, ended is only the opinion of the source.</summary>
    public static string? DiscontinuedBy(SupportSummary line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return (line.State == SupportState.Ended) && (line.LastDay == null) ? $"according to {line.Source ?? "your own list"}" : null;
    }

    public static string State(RetirementEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.Retired is not { } end ? entry.IsOnlyPossible ? "May be affected" : "No retirement date"
            : entry.State == RetirementState.Gone ? end.IsDay ? $"Retired after {end.Value}" : $"Retired in {end.Value}"
            : entry.IsOnlyPossible ? end.IsDay ? $"May be affected after {end.Value}" : $"May be affected from {end.Value}"
            : end.IsDay ? $"Retires after {end.Value}" : $"Retires in {end.Value}";
    }

    /// <returns>Null when there is nothing to add to the state.</returns>
    public static string? Deprecation(RetirementEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        // Without a date, the state alone would not say that it should not be used any more
        return entry.Deprecated is { } start ? $"Deprecated {(start.IsDay ? "after" : "since")} {start.Value}"
            : (entry.State == RetirementState.Deprecated) && !entry.IsOnlyPossible ? "Deprecated"
            : null;
    }

    public static string Replacement(RetirementEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.Replacement == null ? "No replacement is known"
            : entry.ReplacementSince is not { } start ? entry.Replacement
            : $"{entry.Replacement}, available {(start.IsDay ? "after" : "since")} {start.Value}";
    }

    public static string Check(FalseAlarmCheck check) => check switch
    {
        FalseAlarmCheck.UbuntuFixed => "Ubuntu packages that Canonical already fixed",
        FalseAlarmCheck.DotNetPreviews => "Final versions of .NET where only the previews have it",
        _ => check.ToString(),
    };

    public static string Mode(CheckMode mode) => mode switch
    {
        CheckMode.On => "Takes them out of the list",
        CheckMode.Count => "Only marks them",
        CheckMode.Off => "Off",
        _ => mode.ToString(),
    };

    public static string Rule(RuleKind rule) => rule switch
    {
        RuleKind.LowRisk => "Low risk",
        _ => rule.ToString(),
    };

    /// <summary>Why the rule sets something aside.</summary>
    /// <param name="rule">The rule.</param>
    /// <param name="percent">What is at least this likely is not of low risk.</param>
    public static string RuleReason(RuleKind rule, decimal percent) => rule switch
    {
        RuleKind.LowRisk => $"It is of low or medium severity, its likelihood is below {LimitValue(percent)} %, and attackers are not known to use it.",
        _ => "",
    };

    /// <summary>As people write it, so without an exponent.</summary>
    public static string Percent(double value) => RuleChecks.ToDecimal(value).ToString("0.############################", CultureInfo.InvariantCulture);

    /// <summary>Without the zeros that the database adds.</summary>
    public static string LimitValue(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    public static string Unit(LimitUnit unit) => unit switch { LimitUnit.Percent => "%", LimitUnit.Months => "months", _ => "days" };

    public static string Limit(LimitInfo limit, decimal value)
    {
        ArgumentNullException.ThrowIfNull(limit);
        return limit.Unit == LimitUnit.Percent ? $"{LimitValue(value)}\u00a0%" : value == 1 ? $"1 {Unit(limit.Unit)[..^1]}" : $"{LimitValue(value)} {Unit(limit.Unit)}";
    }

    /// <summary>How long something can last, such as "3 months".</summary>
    public static string Months(int value) => value == 12 ? "a year" : Count(value, "month");

    public static string Product(ProductName product) => $"{product.Name} ({(product.Kind == BuildKind.Vm ? Kind(product.Kind) : Kind(product.Kind).ToLowerInvariant())})";

    /// <summary>What a rule asks, one sentence for each condition. All of them have to be true.</summary>
    public static IEnumerable<string> RuleConditions(RuleScope scope)
    {
        if (scope.HighestSeverity is { } highest)
        {
            yield return $"Severity: at most {highest.ToString().ToLowerInvariant()}";
        }

        if (scope.LowestSeverity is { } lowest)
        {
            yield return $"Severity: at least {lowest.ToString().ToLowerInvariant()}";
        }

        if (scope.LikelihoodBelowPercent is { } below)
        {
            yield return $"Likelihood: below {Percent(below)} %";
        }

        if (scope.LikelihoodFromPercent is { } from)
        {
            yield return $"Likelihood: {Percent(from)} % or more";
        }

        if (scope.ComponentTypes is { } types)
        {
            yield return $"Kind of component: {string.Join(" or ", types)}";
        }

        if (scope.ComponentNames is { } names)
        {
            yield return $"Name of component: {string.Join(" or ", names)}";
        }

        yield return scope.Products is { } products ? $"Only in: {string.Join(", ", products.Select(Product))}" : "Everywhere, also in later products";
        if (scope.LastDay is { } day)
        {
            yield return $"Last day: {Day(day)}, in UTC";
        }
    }

    public static string RuleMode(CheckMode mode) => mode switch
    {
        CheckMode.On => "On",
        CheckMode.Count => "Only count",
        CheckMode.Off => "Off",
        _ => mode.ToString(),
    };

    public static string Content(PluginContent content) => content switch
    {
        PluginContent.Findings => "Vulnerabilities",
        PluginContent.SupportDates => "Support dates",
        PluginContent.Retirements => "What a platform removes",
        PluginContent.Fixes => "Fixed versions, for the false alarms",
        _ => content.ToString(),
    };

    public static string Decision(DecisionKind kind) => kind == DecisionKind.RiskAccepted ? "Risk accepted" : "Not affected";

    public static string Decision(DecisionMark mark)
    {
        ArgumentNullException.ThrowIfNull(mark);
        return mark.EndsOn is { } day ? $"{Decision(mark.Kind)} until {Day(day)}" : Decision(mark.Kind);
    }

    /// <returns>Null when no exception is about it, or the exceptions count everywhere where the build runs and it is not open for the next delivery.</returns>
    public static string? OpenIn(BuildSupportRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.OpenIn.Count > 0 ? $"No exception in {string.Join(", ", row.OpenIn)}"
            : row.IsOpenForNext ? "Still open for the next delivery, because this is the newest build"
            : null;
    }

    public static string Cause(ExceptionCause cause) => cause switch
    {
        ExceptionCause.Obligation => "Required by a contract or a law",
        ExceptionCause.NoReplacement => "There is no replacement",
        ExceptionCause.UpdateNotAgreed => "The customer has not agreed to the update yet",
        _ => "Paid extended support covers it",
    };

    public static string Result(CheckResult result) => result switch
    {
        CheckResult.Clean => "No known vulnerabilities",
        CheckResult.Found => "With open vulnerabilities",
        CheckResult.Decided => "Only decided vulnerabilities",
        CheckResult.FalseAlarm => "Only false alarms or decided",
        CheckResult.Covered => "Only covered, false alarms or decided",
        CheckResult.SetAside => "Only set aside, or not open",
        CheckResult.NotChecked => "Not checked",
        CheckResult.NotIdentified => "Not identified",
        CheckResult.NoPublicSource => "Not in any public source",
        _ => NotKnown,
    };

    public static string Kind(BuildKind kind) => kind switch
    {
        BuildKind.Application => "Application",
        BuildKind.Container => "Container",
        BuildKind.Cluster => "Cluster",
        BuildKind.Vm => "VM",
        _ => "Bundle",
    };

    /// <summary>The operating system of a VM.</summary>
    public static string OperatingSystem(VmSystem? system) =>
        system == null ? NotKnown
        : system.Version.Length == 0 ? $"{system.Name}, version not known"
        : $"{system.Name} {system.Version}";

    public static string List(IEnumerable<string> items, int most = 3)
    {
        List<string> all = [.. items];
        return all.Count <= most ? string.Join(", ", all) : $"{string.Join(", ", all.Take(most))} and {all.Count - most} more";
    }

    /// <summary>The name of the site a link goes to.</summary>
    public static string Site(string address)
    {
        var host = new Uri(address).Host;
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }

    /// <summary>The name of a database, as its readers know it.</summary>
    public static string Source(string source) => source == "GITHUB" ? "GitHub Advisories" : source;

    /// <param name="vulnerability">Its number.</param>
    /// <param name="component">Together with the number it identifies the vulnerability.</param>
    /// <param name="tab">The id of the page about it. Empty for the first one.</param>
    public static string FindingAddress(string vulnerability, string component, string tab = "") => $"vulnerability{Below(tab)}?vulnerability={Uri.EscapeDataString(vulnerability)}&component={Uri.EscapeDataString(component)}";

    /// <param name="product">The id of the product.</param>
    /// <param name="line">Its release line. Null when it has none for the version.</param>
    /// <param name="version">Used only without a line.</param>
    /// <param name="tab">The id of the page about it. Empty for the first one.</param>
    public static string SupportAddress(string product, string? line, string version, string tab = "") =>
        $"support-line{Below(tab)}?product={Uri.EscapeDataString(product)}&{(line == null ? $"version={Uri.EscapeDataString(version)}" : $"line={Uri.EscapeDataString(line)}")}";

    public static string EnvironmentAddress(string name, string tab = "") => $"environment{Below(tab)}?name={Uri.EscapeDataString(name)}";

    private static string Below(string tab) => tab.Length == 0 ? "" : $"/{tab}";
}
