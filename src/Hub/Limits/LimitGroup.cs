namespace Yextly.Vardhall.Hub.Limits;

/// <summary>Limits where one is the highest.</summary>
/// <param name="Highest">The one that the others stay below.</param>
/// <param name="Others">The others.</param>
/// <param name="CanBeEqual">Whether another one can have the same value.</param>
/// <param name="Name">What they are, for people.</param>
internal sealed record LimitGroup(string Highest, IReadOnlyList<string> Others, bool CanBeEqual, string Name)
{
    public bool Contains(string name) => (name == Highest) || Others.Contains(name);

    /// <param name="getValue">What each limit is, or would be.</param>
    /// <returns>Which ones do not fit, for people. Null when all do.</returns>
    public string? FindConflict(Func<string, decimal> getValue)
    {
        ArgumentNullException.ThrowIfNull(getValue);

        var highest = getValue(Highest);
        return Others.FirstOrDefault(x => CanBeEqual ? getValue(x) > highest : getValue(x) >= highest) is { } name
            ? $"{name} would be {LimitDefinition.Write(getValue(name))}, and {Highest} {LimitDefinition.Write(highest)}. The first one {(CanBeEqual ? "cannot be higher" : "has to be lower")} than the second one."
            : null;
    }
}
