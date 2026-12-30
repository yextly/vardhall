namespace Yextly.Vardhall.Web.Client.Layout;

/// <param name="Title">Null for the entries at the top.</param>
/// <param name="Items">In the order of the menu.</param>
public sealed record MenuGroup(string? Title, IReadOnlyList<MenuItem> Items);
