using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Limits;

/// <summary>The limits of this instance at one moment. It never changes, so whoever has it never mixes old and new values.</summary>
internal sealed class InstanceLimits
{
    private readonly Dictionary<string, LimitInfo> _limits;
    private readonly List<LimitGroup> _conflicts;

    private InstanceLimits(IReadOnlyCollection<StoredLimit> rows)
    {
        var stored = rows.ToDictionary(x => x.Name, StringComparer.Ordinal);
        All = [.. LimitCatalog.All.Select(x => Create(x, stored.GetValueOrDefault(x.Name)))];
        // The defaults of all of them, because nobody knows which one is wrong
        _conflicts = [.. LimitCatalog.Groups.Where(x => x.FindConflict(name => All.First(l => l.Name == name).Value) != null)];
        if (_conflicts.Count > 0)
        {
            All = [.. All.Select(x => FindConflict(x.Name) != null ? x with { Value = x.Default, IsIgnored = stored.ContainsKey(x.Name) } : x)];
        }

        _limits = All.ToDictionary(x => x.Name, StringComparer.Ordinal);
        Version = GetVersion(rows);
    }

    public static InstanceLimits Default { get; } = new([]);

    public IReadOnlyList<LimitInfo> All { get; }

    /// <summary>The same for the same values.</summary>
    public string Version { get; }

    /// <summary>For so long a build or a link counts, unless somebody renews it.</summary>
    public TimeSpan Expiry => GetDays(LimitNames.Expiry);

    /// <summary>For so long the pages announce it before.</summary>
    public TimeSpan ExpiryWarning => GetDays(LimitNames.ExpiryWarning);

    public TimeSpan SupportDataAge => GetDays(LimitNames.SupportDataAge);

    public int SupportEndsSoonDays => (int)Get(LimitNames.SupportEndsSoon);

    public int ShortSbomPercent => (int)Get(LimitNames.ShortSbom);

    public TimeSpan FixesAge => GetDays(LimitNames.FixesAge);

    public TimeSpan RuleSourceAge => GetDays(LimitNames.RuleSourceAge);

    /// <summary>From 0 to 1, as the sources say it.</summary>
    public double UrgentLikelihood => GetShare(LimitNames.UrgentLikelihood);

    /// <summary>The same in percent, as people write it.</summary>
    public decimal UrgentPercent => Get(LimitNames.UrgentLikelihood);

    /// <summary>The same for what is high or critical.</summary>
    public double SevereLikelihood => GetShare(LimitNames.SevereLikelihood);

    /// <summary>What is at least this likely is not of low risk.</summary>
    public double LowRiskLikelihood => GetShare(LimitNames.LowRiskLikelihood);

    /// <summary>The same in percent, as people write it.</summary>
    public decimal LowRiskPercent => Get(LimitNames.LowRiskLikelihood);

    public int AcceptedRiskMonths => (int)Get(LimitNames.AcceptedRisk);

    public int ExceptionReviewMonths => (int)Get(LimitNames.ExceptionReview);

    public int KeyMonths => (int)Get(LimitNames.Key);

    /// <returns>The limits that it does not fit to, so all of them have their defaults. Null when it fits.</returns>
    public LimitGroup? FindConflict(string name) => _conflicts.Find(x => x.Contains(name));

    /// <summary>Why a value that is stored does not count, for people.</summary>
    public string DescribeIgnored(LimitInfo limit)
    {
        ArgumentNullException.ThrowIfNull(limit);

        var reason = FindConflict(limit.Name) is { } group ? $"The stored value of the limit {limit.Name} does not count, because {group.Name} do not fit together" : $"The stored value of the limit {limit.Name} is not accepted by this version of Vardhall";
        return $"{reason}, so its default of {LimitDefinition.Write(limit.Default)} counts.";
    }

    /// <param name="rows">Everything that is stored, also what this version does not know.</param>
    public static InstanceLimits Create(IReadOnlyCollection<StoredLimit> rows) => rows.Count == 0 ? Default : new(rows);

    private static string GetVersion(IEnumerable<StoredLimit> rows) =>
        string.Join(';', rows.OrderBy(x => x.Name, StringComparer.Ordinal).Select(x => $"{x.Name}={LimitDefinition.Write(x.Value)}"));

    private decimal Get(string name) => _limits[name].Value;

    private TimeSpan GetDays(string name) => TimeSpan.FromDays((int)Get(name));

    // First divided and then rounded, so 0.7 % is the same number as 0.007 from a source
    private double GetShare(string name) => (double)(Get(name) / 100);

    // Another version can have accepted more. The page is the only place to correct it, so the hub has to start
    private static LimitInfo Create(LimitDefinition definition, StoredLimit? row)
    {
        var isIgnored = (row != null) && !definition.Accepts(row.Value);
        return new LimitInfo
        {
            Name = definition.Name,
            Unit = definition.Unit,
            Value = (row == null) || isIgnored ? definition.Default : row.Value,
            Default = definition.Default,
            Minimum = definition.Minimum,
            Maximum = definition.Maximum,
            IsLowerLessStrict = definition.IsLowerLessStrict,
            IsIgnored = isIgnored,
            ChangedBy = row?.ChangedBy,
            ChangedAt = row?.ChangedAt,
        };
    }
}
