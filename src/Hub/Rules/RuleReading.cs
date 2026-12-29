using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Storage;

namespace Yextly.Vardhall.Hub.Rules;

/// <summary>What the page of the rules needs to count.</summary>
/// <param name="Snapshot">The reading.</param>
/// <param name="Limits">What no rule sets aside.</param>
/// <param name="Rules">Those that somebody wrote.</param>
/// <param name="Today">In UTC.</param>
internal sealed record RuleReading(Snapshot Snapshot, RuleLimits Limits, IReadOnlyList<StoredRule> Rules, DateOnly Today);
