using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Web.Reading;

internal static class Ratings
{
    public static Rating GetRating(this Vulnerability vulnerability) =>
        new(Enum.TryParse<Severity>(vulnerability.Severity, ignoreCase: true, out var severity) ? severity : Severity.Unassigned, vulnerability.Score);
}
