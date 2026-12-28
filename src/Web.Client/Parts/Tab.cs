namespace Yextly.Vardhall.Web.Client.Parts;

/// <summary>One of the pages about the same thing.</summary>
/// <param name="Id">The last part of its address. Empty for the first one.</param>
/// <param name="Name">For people.</param>
/// <param name="Address">Where it is.</param>
/// <param name="Count">How much is there. Null when that is not known, or says nothing.</param>
public sealed record Tab(string Id, string Name, string Address, int? Count = null)
{
    /// <summary>The one an address asks for. An unknown one leads to the first.</summary>
    public static Tab Find(IReadOnlyList<Tab> tabs, string? id)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        return tabs.FirstOrDefault(x => x.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase)) ?? tabs[0];
    }
}
