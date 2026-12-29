using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.SignIn;

internal sealed class KeyService(VardhallDbContext database, AuditLog audit, RequestLimits limits, TimeProvider clock)
{
    /// <summary>Always the same, so tools that search code for leaked secrets can recognize a key.</summary>
    public const string Prefix = "vardhall_";

    private const int MaximumName = 100;

    public async Task<IReadOnlyList<KeyInfo>> GetAllAsync(CancellationToken cancellationToken)
    {
        var all = await database.Keys.AsNoTracking().OrderBy(x => x.Name).ThenByDescending(x => x.CreatedAt).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. all.Select(Describe)];
    }

    public async Task<(KeyCreated? Key, string? Problem)> CreateAsync(ClaimsPrincipal actor, KeyRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var name = request.Name?.Trim() ?? "";
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        if (name.Length is 0 or > MaximumName)
        {
            return (null, $"A key needs a name of 1 to {MaximumName} characters, such as the pipeline that uses it.");
        }

        if (!Enum.IsDefined(request.Purpose))
        {
            return (null, "Choose what the key is for.");
        }

        var months = (await limits.GetAsync(cancellationToken).ConfigureAwait(false)).KeyMonths;
        if ((request.ExpiresOn <= today) || (request.ExpiresOn > today.AddMonths(months)))
        {
            return (null, $"A key ends on a day after today, and at most {Text.Months(months)} from now.");
        }

        var token = SecretToken.Create();
        var key = new ApiKey
        {
            Id = Guid.CreateVersion7(),
            TokenHash = SecretToken.Hash(token)!,
            Name = name,
            Purpose = request.Purpose,
            CreatedAt = now,
            ExpiresAt = new DateTimeOffset(request.ExpiresOn, TimeOnly.MinValue, TimeSpan.Zero),
        };
        database.Keys.Add(key);
        audit.Add(actor, $"Created a key, {key.Purpose}", name);
        await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return (new KeyCreated(Prefix + token, Describe(key)), null);
    }

    public async Task<bool> RevokeAsync(ClaimsPrincipal actor, Guid id, CancellationToken cancellationToken)
    {
        var key = await database.Keys.SingleOrDefaultAsync(x => x.Id == id, cancellationToken).ConfigureAwait(false);
        if (key is { RevokedAt: null })
        {
            key.RevokedAt = clock.GetUtcNow();
            audit.Add(actor, "Revoked a key", key.Name);
            await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return key != null;
    }

    private static KeyInfo Describe(ApiKey key) =>
        new() { Id = key.Id, Name = key.Name, Purpose = key.Purpose, ExpiresAt = key.ExpiresAt, RevokedAt = key.RevokedAt, LastUsedAt = key.LastUsedAt };
}
