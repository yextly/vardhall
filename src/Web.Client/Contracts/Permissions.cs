namespace Yextly.Vardhall.Web.Client.Contracts;

/// <summary>What somebody may do. The addresses of the API ask for them, and never for a role.</summary>
public static class Permissions
{
    /// <summary>Overview, vulnerabilities, end of life, platforms, exceptions and expiry.</summary>
    public const string RisksRead = "risks.read";

    /// <summary>Search, applications, containers, bundles, clusters, VMs, environments and builds.</summary>
    public const string InventoryRead = "inventory.read";

    public const string DecisionsWrite = "decisions.write";

    public const string ExceptionsWrite = "exceptions.write";

    public const string RulesRead = "rules.read";

    /// <summary>Writes rules that only count.</summary>
    public const string RulesWrite = "rules.write";

    /// <summary>Turns rules on, and changes those that are on. It needs <see cref="RulesWrite"/> too.</summary>
    public const string RulesActivate = "rules.activate";

    /// <summary>The page with the limits. Their values are in the texts of all pages, so every reader gets those.</summary>
    public const string LimitsRead = "limits.read";

    public const string LimitsWrite = "limits.write";

    /// <summary>Chooses what happens when a build expires.</summary>
    public const string ExpiryWrite = "expiry.write";

    public const string PluginsRead = "plugins.read";

    /// <summary>Sees the cause of a problem, which can name plugins and their sources.</summary>
    public const string PluginsDetails = "plugins.details";

    /// <summary>As strong as an administrator, because it can give every role.</summary>
    public const string AccountsManage = "accounts.manage";

    public const string KeysManage = "keys.manage";

    public const string AuditRead = "audit.read";

    /// <summary>Only for keys. A person has no program that sends files.</summary>
    public const string SbomsUpload = "sboms.upload";

    /// <summary>Only for keys. Says what runs.</summary>
    public const string LinksWrite = "links.write";

    /// <summary>Only for keys. Apart from <see cref="LinksWrite"/>, so a pipeline that only reports cannot end anything.</summary>
    public const string BuildsRetire = "builds.retire";
}
