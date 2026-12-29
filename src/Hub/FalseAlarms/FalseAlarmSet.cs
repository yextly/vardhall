using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.FalseAlarms;

/// <summary>The false alarms in one reading.</summary>
internal sealed class FalseAlarmSet
{
    private readonly Dictionary<Finding, Evidence> _evidence = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Finding> _closed = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Finding> _heldBack = new(ReferenceEqualityComparer.Instance);

    private FalseAlarmSet()
    {
    }

    public static FalseAlarmSet Empty { get; } = new();

    /// <param name="findings">What the sources say.</param>
    /// <param name="fixes">What the makers fixed.</param>
    /// <param name="settings">What each check does.</param>
    /// <param name="missesFindings">Whether an answer of a plugin is missing, or so old that nobody knows what attackers use now. Then all of them stay open.</param>
    public static FalseAlarmSet Create(IReadOnlyCollection<Finding> findings, FixCatalog fixes, FalseAlarmSettings settings, bool missesFindings = false)
    {
        ArgumentNullException.ThrowIfNull(findings);
        ArgumentNullException.ThrowIfNull(settings);

        var result = new FalseAlarmSet();
        // Another source can say it under another number
        var exploited = LinkedNumbers.Find(findings, x => x.IsExploited == true);
        // Other sources can report the same problem in the same build. One that is not proven wrong keeps it open
        foreach (var records in findings.GroupBy(x => (x.Project, x.Vulnerability.Id, Origin: FalseAlarmRules.GetOrigin(x))))
        {
            List<(Finding Finding, Evidence? Evidence)> all = [.. records.Select(x => (x, FalseAlarmRules.Find(x, fixes)))];
            if (all.Exists(x => (x.Evidence == null) || (settings.Modes[x.Evidence.Check] == CheckMode.Off)))
            {
                continue;
            }

            // Only a person can close what attackers use, or what nobody says this of
            var isClosed = all.TrueForAll(x => (settings.Modes[x.Evidence!.Check] == CheckMode.On) && (x.Finding.Vulnerability.IsExploited == false) && !exploited.Include(x.Finding.Vulnerability));
            foreach (var (finding, evidence) in all)
            {
                result._evidence.Add(finding, evidence!);
                if (isClosed)
                {
                    (missesFindings ? result._heldBack : result._closed).Add(finding);
                }
            }
        }

        return result;
    }

    /// <summary>Why it is a false alarm, also when it stays open. Null when nothing says that it is one.</summary>
    public Evidence? Find(Finding finding) => _evidence.GetValueOrDefault(finding);

    /// <summary>Whether it leaves the open ones.</summary>
    public bool IsClosed(Finding finding) => _closed.Contains(finding);

    /// <summary>Whether it would leave them, and does not only because an answer of a plugin is missing or too old.</summary>
    public bool IsHeldBack(Finding finding) => _heldBack.Contains(finding);
}
