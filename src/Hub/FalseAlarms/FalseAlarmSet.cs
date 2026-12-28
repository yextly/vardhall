using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.FalseAlarms;

/// <summary>The false alarms in one reading.</summary>
internal sealed class FalseAlarmSet
{
    private readonly Dictionary<Finding, Evidence> _evidence = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Finding> _closed = new(ReferenceEqualityComparer.Instance);

    private FalseAlarmSet()
    {
    }

    public static FalseAlarmSet Empty { get; } = new();

    public static FalseAlarmSet Create(IEnumerable<Finding> findings, FixCatalog fixes, FalseAlarmSettings settings)
    {
        ArgumentNullException.ThrowIfNull(findings);
        ArgumentNullException.ThrowIfNull(settings);

        var result = new FalseAlarmSet();
        // Other sources can report the same problem in the same build. One that is not proven wrong keeps it open
        foreach (var records in findings.GroupBy(x => (x.Project, Key: FindingKey.Create(x))))
        {
            List<(Finding Finding, Evidence? Evidence)> all = [.. records.Select(x => (x, FalseAlarmRules.Find(x, fixes)))];
            if (all.Exists(x => (x.Evidence == null) || (settings.Modes[x.Evidence.Check] == CheckMode.Off)))
            {
                continue;
            }

            // Only a person can close what attackers use, or what nobody says this of
            var isClosed = all.TrueForAll(x => (settings.Modes[x.Evidence!.Check] == CheckMode.On) && (x.Finding.Vulnerability.IsExploited == false));
            foreach (var (finding, evidence) in all)
            {
                result._evidence.Add(finding, evidence!);
                if (isClosed)
                {
                    result._closed.Add(finding);
                }
            }
        }

        return result;
    }

    /// <summary>Why it is a false alarm, also when it stays open. Null when nothing says that it is one.</summary>
    public Evidence? Find(Finding finding) => _evidence.GetValueOrDefault(finding);

    /// <summary>Whether it leaves the open ones.</summary>
    public bool IsClosed(Finding finding) => _closed.Contains(finding);
}
