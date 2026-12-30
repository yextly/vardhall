using Yextly.Vardhall.Web.Client.Parts;

namespace Yextly.Vardhall.Web.Client.Layout;

/// <param name="Address">Its page.</param>
/// <param name="Name">For people.</param>
/// <param name="Icon">In front of the name.</param>
/// <param name="Permission">Without it, the menu does not show the page.</param>
/// <param name="Below">The first part of the address of the pages below it.</param>
/// <param name="Note">What the page is for, on the summary of the administration.</param>
public sealed record MenuItem(string Address, string Name, IconName Icon, string Permission, string? Below = null, string? Note = null);
