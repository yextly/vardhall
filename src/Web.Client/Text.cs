using System.Globalization;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Web.Client;

/// <summary>How the pages write numbers, times and addresses.</summary>
public static class Text
{
    public const string NotKnown = "Not known";

    public static string Number(int value) => value.ToString("N0", CultureInfo.InvariantCulture);

    public static string Number(int? value) => value is { } number ? Number(number) : NotKnown;

    public static string Count(int value, string singular, string? plural = null) => $"{Number(value)} {(value == 1 ? singular : plural ?? $"{singular}s")}";

    /// <summary>In the time zone of the browser.</summary>
    public static string Time(DateTimeOffset value, DateTimeOffset? now = null)
    {
        var (local, today) = (value.ToLocalTime(), (now ?? DateTimeOffset.Now).ToLocalTime());
        var day = local.Date == today.Date ? "Today" : local.ToString(local.Year == today.Year ? "d MMM" : "d MMM yyyy", CultureInfo.InvariantCulture);
        return $"{day}, {local.ToString("HH:mm", CultureInfo.InvariantCulture)}";
    }

    public static string Rating(Rating rating)
    {
        ArgumentNullException.ThrowIfNull(rating);
        var score = rating.Score?.ToString(" 0.0", CultureInfo.InvariantCulture);
        return rating.Severity == Severity.Unassigned ? $"Severity not known{score}" : $"{rating.Severity}{score}";
    }

    public static string Day(DateOnly value) => value.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    /// <param name="state">The state of a release line.</param>
    /// <param name="day">The last day with support. Null when it is not known, or not decided yet.</param>
    public static string State(SupportState state, DateOnly? day) => state switch
    {
        SupportState.Ended => day is { } last ? $"Ended {Day(last)}" : "Ended",
        SupportState.EndsSoon => day is { } last ? $"Ends {Day(last)}" : "Ends soon",
        SupportState.Supported => day is { } last ? $"Supported until {Day(last)}" : "Supported",
        _ => NotKnown,
    };

    public static string State(ApiEntry api)
    {
        ArgumentNullException.ThrowIfNull(api);
        return api.State switch
        {
            ApiState.Gone => $"Gone since {api.RemovedIn}",
            ApiState.Leaving => $"Removed in {api.RemovedIn}",
            _ => "Deprecated",
        };
    }

    public static string Replacement(ApiEntry api)
    {
        ArgumentNullException.ThrowIfNull(api);
        return api.Replacement == null ? "No replacement is known" : api.ReplacementSince == null ? api.Replacement : $"{api.Replacement}, since {api.ReplacementSince}";
    }

    public static string Content(PluginContent content) => content switch
    {
        PluginContent.Findings => "Vulnerabilities",
        PluginContent.SupportDates => "Support dates",
        PluginContent.KubernetesApis => "Kubernetes APIs",
        _ => content.ToString(),
    };

    public static string Decision(DecisionKind kind) => kind == DecisionKind.RiskAccepted ? "Risk accepted" : "Not affected";

    public static string Decision(DecisionMark mark)
    {
        ArgumentNullException.ThrowIfNull(mark);
        return mark.EndsOn is { } day ? $"{Decision(mark.Kind)} until {Day(day)}" : Decision(mark.Kind);
    }

    public static string Kind(BuildKind kind) => kind switch
    {
        BuildKind.Application => "Application",
        BuildKind.Container => "Container",
        _ => "Bundle",
    };

    public static string List(IEnumerable<string> items, int most = 3)
    {
        List<string> all = [.. items];
        return all.Count <= most ? string.Join(", ", all) : $"{string.Join(", ", all.Take(most))} and {all.Count - most} more";
    }

    public static string FindingAddress(string vulnerability, string component) => $"vulnerability?vulnerability={Uri.EscapeDataString(vulnerability)}&component={Uri.EscapeDataString(component)}";

    /// <param name="product">The id of the product.</param>
    /// <param name="line">Its release line. Null when it has none for the version.</param>
    /// <param name="version">Used only without a line.</param>
    public static string SupportAddress(string product, string? line, string version) =>
        $"support-line?product={Uri.EscapeDataString(product)}&{(line == null ? $"version={Uri.EscapeDataString(version)}" : $"line={Uri.EscapeDataString(line)}")}";

    public static string EnvironmentAddress(string name) => $"environment?name={Uri.EscapeDataString(name)}";
}
