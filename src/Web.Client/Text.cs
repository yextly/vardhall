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

    public static string FindingAddress(string vulnerability, string component) => $"finding?vulnerability={Uri.EscapeDataString(vulnerability)}&component={Uri.EscapeDataString(component)}";

    public static string EnvironmentAddress(string name) => $"environment?name={Uri.EscapeDataString(name)}";
}
