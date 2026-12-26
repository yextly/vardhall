using System.Security.Claims;
using Yextly.Vardhall.Web.Storage;

namespace Yextly.Vardhall.Web.SignIn;

/// <summary>Adds entries. They are saved together with the change that they describe.</summary>
internal sealed class AuditLog(VardhallDbContext database, TimeProvider clock)
{
    /// <summary>What Vardhall does by itself, or somebody with access to its container.</summary>
    public const string System = "Vardhall";

    /// <summary>The name that was typed is not kept, because people type a password there by mistake.</summary>
    public const string Unknown = "Unknown account";

    public void Add(ClaimsPrincipal actor, string action, string? subject = null) => Add(actor.Identity?.Name ?? Unknown, action, subject);

    public void Add(string actor, string action, string? subject = null, string? provider = null) =>
        database.AuditEntries.Add(new AuditEntry { Time = clock.GetUtcNow(), Actor = actor, Action = action, Subject = subject, Provider = provider });
}
