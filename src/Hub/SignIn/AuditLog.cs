using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.Storage;

namespace Yextly.Vardhall.Hub.SignIn;

/// <summary>Adds entries. They are saved together with the change that they describe.</summary>
internal sealed partial class AuditLog(VardhallDbContext database, TimeProvider clock, ILogger<AuditLog> logger)
{
    /// <summary>What Vardhall does by itself, or somebody with access to its container.</summary>
    public const string System = "Vardhall";

    /// <summary>The name that was typed is not kept, because people type a password there by mistake.</summary>
    public const string Unknown = "Unknown account";

    /// <summary>How a key is named. No user name has a space, so a key cannot look like a person.</summary>
    public static string GetActor(ClaimsPrincipal key) => $"Key {key.Identity?.Name}";

    public void Add(ClaimsPrincipal actor, string action, string? subject = null) => Add(actor.Identity?.Name ?? Unknown, action, subject);

    public void Add(string actor, string action, string? subject = null, string? provider = null) =>
        database.AuditEntries.Add(new AuditEntry { Time = clock.GetUtcNow(), Actor = actor, Action = action, Subject = subject == null ? null : Clean(subject), Provider = provider });

    /// <summary>Records a change with everything before and after it.</summary>
    public void AddChange(ClaimsPrincipal actor, string action, string subject, string? before, string? after) => AddChange(actor.Identity?.Name ?? Unknown, action, subject, before, after);

    public void AddChange(string actor, string action, string subject, string? before, string? after) =>
        database.AuditEntries.Add(new AuditEntry { Time = clock.GetUtcNow(), Actor = actor, Action = action, Subject = Clean(subject), Before = before, After = after });

    /// <summary>Records what a key did in another system. That is done already, so a failure here must not look like one there.</summary>
    /// <remarks>Without the token of the request, because the entry counts also when the sender is gone.</remarks>
    public async Task SaveAsync(ClaimsPrincipal key, string action, string subject, string? after = null)
    {
        var actor = GetActor(key);
        subject = Clean(subject);
        try
        {
            AddChange(actor, action, subject, before: null, after);
            await database.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when ((ex is DbUpdateException) || SignInSetup.IsFromDatabase(ex))
        {
            LogMissing(ex, actor, action, subject);
        }
    }

    public void AddRefusedSignIn(HttpContext context, Account? account, string action, string provider) =>
        database.AuditEntries.Add(new AuditEntry { Time = clock.GetUtcNow(), Actor = account?.UserName ?? Unknown, Action = action, Provider = provider, Address = ClientAddress.Read(context) });

    // PostgreSQL does not take every character, and nobody may keep an entry away with one
    private static string Clean(string subject)
    {
        var text = string.Create(Math.Min(subject.Length, AuditEntry.MaximumSubject), subject, static (target, source) =>
        {
            for (var i = 0; i < target.Length; i++)
            {
                target[i] = char.IsControl(source[i]) || char.IsSurrogate(source[i]) ? '?' : source[i];
            }
        });
        return subject.Length > text.Length ? $"{text.AsSpan(0, text.Length - 1)}…" : text;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The audit log has no entry for this, because the database did not take it: {Actor}, {Action}, {Subject}")]
    private partial void LogMissing(Exception exception, string actor, string action, string subject);
}
