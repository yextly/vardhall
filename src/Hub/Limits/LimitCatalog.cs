using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Limits;

/// <summary>All the limits of this version. This is the only place in the code with their defaults and ranges.</summary>
internal static class LimitCatalog
{
    public static IReadOnlyList<LimitDefinition> All { get; } =
    [
        new() { Name = LimitNames.EnvironmentAge, Unit = LimitUnit.Days, Default = 30, Minimum = 1, Maximum = 365 },
        new() { Name = LimitNames.SupportDataAge, Unit = LimitUnit.Days, Default = 30, Minimum = 1, Maximum = 365 },
        new() { Name = LimitNames.SupportEndsSoon, Unit = LimitUnit.Days, Default = 90, Minimum = 1, Maximum = 730, IsLowerLessStrict = true },
        new() { Name = LimitNames.ShortSbom, Unit = LimitUnit.Percent, Default = 50, Minimum = 10, Maximum = 90 },
    ];

    /// <returns>Null when this version has no such limit.</returns>
    public static LimitDefinition? Find(string name) => All.FirstOrDefault(x => x.Name == name);
}
