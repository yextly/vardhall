using Yextly.Vardhall.Web.Client.Contracts;
using Yextly.Vardhall.Web.Client.Parts;
using Yextly.Vardhall.Web.Client.SignIn;

namespace Yextly.Vardhall.Web.Client.Layout;

/// <summary>The pages that change how Vardhall counts, where its data comes from, or who gets in. Nobody needs them every day, so they have a menu of their own.</summary>
public static class Administration
{
    public const string Address = "administration";
    public const string Name = "Administration";

    public static IReadOnlyList<MenuGroup> Groups { get; } =
    [
        new("What counts",
        [
            new("rules", "Rules", IconName.Rules, Permissions.RulesRead, Note: "Set vulnerabilities aside, or mark them as urgent"),
            new("limits", "Limits", IconName.Limits, Permissions.LimitsRead, Note: "When something is old, urgent or over, and what happens then"),
        ]),
        new("Data sources", [new("plugins", "Plugins", IconName.Plugins, Permissions.PluginsRead, Note: "Where the builds, the vulnerabilities and the support dates come from")]),
        new("Access",
        [
            new("accounts", "Accounts", IconName.Accounts, Permissions.AccountsManage, Note: "Who can sign in, and what they may do"),
            new("keys", "Keys", IconName.Keys, Permissions.KeysManage, Note: "For pipelines and other programs"),
            new("audit", "Audit log", IconName.AuditLog, Permissions.AuditRead, Note: "Who signed in, and who changed what"),
        ]),
    ];

    /// <summary>Without any, the pages do not mention the administration.</summary>
    public static bool IsVisible(SessionState state) => FindVisible(Groups, state).Any();

    public static IEnumerable<MenuGroup> FindVisible(IEnumerable<MenuGroup> groups, SessionState state) =>
        groups.Select(x => x with { Items = [.. x.Items.Where(i => state.May(i.Permission))] }).Where(x => x.Items.Count > 0);
}
