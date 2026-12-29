using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Storage;

namespace Yextly.Vardhall.Hub.Limits;

/// <summary>Changes the limits of this instance.</summary>
internal sealed class LimitService(VardhallDbContext database, AuditLog audit, LimitCache cache, TimeProvider clock)
{
    /// <summary>Changes all of them, or none.</summary>
    /// <returns>Null when it is done, and otherwise why not.</returns>
    public async Task<(int Status, string Reason)?> ChangeAsync(ClaimsPrincipal actor, LimitRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var values = new List<(LimitDefinition Definition, decimal Value)>();
        foreach (var (name, element) in request.Limits)
        {
            if (LimitCatalog.Find(name) is not { } definition)
            {
                return (StatusCodes.Status400BadRequest, $"There is no limit with the name \"{name}\".");
            }

            if (definition.Read(element) is not { } value)
            {
                return (StatusCodes.Status400BadRequest, definition.DescribeRange());
            }

            values.Add((definition, value));
        }

        try
        {
            return await SaveAsync(actor, request.Version, values, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            cache.Clear();
        }
    }

    // The log is in the same transaction. So a change without an entry is not made
    private async Task<(int Status, string Reason)?> SaveAsync(ClaimsPrincipal actor, string version, List<(LimitDefinition Definition, decimal Value)> values, CancellationToken cancellationToken)
    {
        var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await database.LockLimitsAsync(cancellationToken).ConfigureAwait(false);
            var rows = await database.Limits.ToListAsync(cancellationToken).ConfigureAwait(false);
            var before = InstanceLimits.Create(rows);
            if (before.Version != version)
            {
                return (StatusCodes.Status409Conflict, "Somebody else changed the limits. Look at them as they are now, and try again.");
            }

            var chosen = values.ToDictionary(x => x.Definition.Name, x => x.Value);
            if (LimitCatalog.FindConflict(name => chosen.TryGetValue(name, out var value) ? value : GetStored(name)) is { } conflict)
            {
                return (StatusCodes.Status400BadRequest, conflict);
            }

            foreach (var definition in LimitCatalog.All)
            {
                var row = rows.Find(x => x.Name == definition.Name);
                // Likelihoods that did not fit together can count now, although nobody chose them again
                var isUnused = (row != null) && before.HasConflict && LimitCatalog.IsLikelihood(definition.Name);
                if (chosen.TryGetValue(definition.Name, out var value) || isUnused)
                {
                    Change(actor, definition, row, chosen.ContainsKey(definition.Name) ? value : GetStored(definition.Name), isUnused);
                }
            }

            await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            // Not stopped any more, because nobody could say whether it was done
            await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            return null;

            decimal GetStored(string name)
            {
                var definition = LimitCatalog.Find(name)!;
                return rows.Find(x => x.Name == name) is { } row && definition.Accepts(row.Value) ? row.Value : definition.Default;
            }
        }
    }

    private void Change(ClaimsPrincipal actor, LimitDefinition definition, StoredLimit? row, decimal value, bool isUnused)
    {
        var before = isUnused && definition.Accepts(row!.Value) ? $"{LimitDefinition.Write(row.Value)} (not used, because the likelihoods did not fit together)" : definition.Describe(row?.Value ?? definition.Default);
        // A row with the default would say that somebody chose it for good, although it has to follow a later version
        if (value == definition.Default)
        {
            if (row == null)
            {
                return;
            }

            database.Limits.Remove(row);
        }
        else if (row == null)
        {
            database.Limits.Add(new StoredLimit { Name = definition.Name, Value = value, ChangedBy = actor.Identity!.Name!, ChangedAt = clock.GetUtcNow() });
        }
        else if ((row.Value == value) && !isUnused)
        {
            return;
        }
        else
        {
            (row.Value, row.ChangedBy, row.ChangedAt) = (value, actor.Identity!.Name!, clock.GetUtcNow());
        }

        audit.AddChange(actor, value == definition.Default ? "Set a limit back to its default" : "Changed a limit", definition.Name, before, definition.Describe(value));
    }
}
