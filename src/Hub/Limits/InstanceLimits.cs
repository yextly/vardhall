using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Limits;

/// <summary>The limits of this instance at one moment. It never changes, so whoever has it never mixes old and new values.</summary>
internal sealed class InstanceLimits
{
    private readonly Dictionary<string, LimitInfo> _limits;

    private InstanceLimits(IReadOnlyCollection<StoredLimit> rows)
    {
        var stored = rows.ToDictionary(x => x.Name, StringComparer.Ordinal);
        All = [.. LimitCatalog.All.Select(x => Create(x, stored.GetValueOrDefault(x.Name)))];
        _limits = All.ToDictionary(x => x.Name, StringComparer.Ordinal);
        Version = GetVersion(rows);
    }

    public static InstanceLimits Default { get; } = new([]);

    public IReadOnlyList<LimitInfo> All { get; }

    /// <summary>The same for the same values.</summary>
    public string Version { get; }

    public TimeSpan EnvironmentAge => GetDays(LimitNames.EnvironmentAge);

    public TimeSpan SupportDataAge => GetDays(LimitNames.SupportDataAge);

    public int SupportEndsSoonDays => (int)Get(LimitNames.SupportEndsSoon);

    public int ShortSbomPercent => (int)Get(LimitNames.ShortSbom);

    /// <param name="rows">Everything that is stored, also what this version does not know.</param>
    public static InstanceLimits Create(IReadOnlyCollection<StoredLimit> rows) => rows.Count == 0 ? Default : new(rows);

    private static string GetVersion(IEnumerable<StoredLimit> rows) =>
        string.Join(';', rows.OrderBy(x => x.Name, StringComparer.Ordinal).Select(x => $"{x.Name}={LimitDefinition.Write(x.Value)}"));

    private decimal Get(string name) => _limits[name].Value;

    private TimeSpan GetDays(string name) => TimeSpan.FromDays((int)Get(name));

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
