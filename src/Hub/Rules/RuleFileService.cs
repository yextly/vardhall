using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Rules;

/// <summary>Moves rules between files and the database.</summary>
internal sealed class RuleFileService(VardhallDbContext database, AuditLog audit, RuleDirectory directory, TimeProvider clock)
{
    private static readonly JsonSerializerOptions _readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>All the rules as one file. One that this version cannot use is in it as it is stored, so nothing is left out without a word.</summary>
    public async Task<byte[]> ExportAsync(CancellationToken cancellationToken)
    {
        var rules = await database.OwnRules.AsNoTracking().OrderBy(x => x.Name).ThenBy(x => x.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return JsonSerializer.SerializeToUtf8Bytes(
            new JsonObject { ["format"] = RuleFile.CurrentFormat, ["rules"] = new JsonArray([.. rules.Select(RuleJson.CreateNode)]) },
            _readable);
    }

    /// <summary>Adds the rules of a file that are not there yet. They only count, as every new rule.</summary>
    /// <returns>What was done, or why nothing was.</returns>
    /// <exception cref="RuleFileException">The file cannot be used.</exception>
    public async Task<(RuleImport? Done, string? Refusal)> ImportAsync(ClaimsPrincipal actor, Stream stream, CancellationToken cancellationToken)
    {
        var rules = await RuleFileReader.ReadAsync(stream, "This", cancellationToken).ConfigureAwait(false);
        var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await database.LockDecisionsAsync(cancellationToken).ConfigureAwait(false);
            var stored = await database.OwnRules.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
            var known = stored.Select(x => (x.Name, x.Reason, Scope: Normalize(x.Scope))).ToHashSet();
            var added = rules.Where(x => known.Add((x.Name, x.Reason, RuleJson.Write(x.Rule)))).ToList();
            if (stored.Count + added.Count > RuleChecks.MaximumRules)
            {
                return (null, $"There can be {RuleChecks.MaximumRules} rules. There are {stored.Count}, and the file has {added.Count} more. Nothing was added.");
            }

            foreach (var rule in added)
            {
                Add(actor.Identity!.Name!, rule, StoredRule.OnlyCounts, source: null);
            }

            await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return (new RuleImport(added.Count, rules.Count - added.Count), null);
        }
    }

    /// <summary>Makes the rules that came from files the same as the files. Everything or nothing, and never a rule that a person wrote.</summary>
    /// <exception cref="RuleFileException">The files cannot be used. Nothing was changed.</exception>
    public async Task ApplyAsync(CancellationToken cancellationToken)
    {
        if (directory.Path is not { } path)
        {
            return;
        }

        HashSet<Guid> missing = [];
        var files = await RuleFileReader.ReadDirectoryAsync(path, cancellationToken).ConfigureAwait(false);
        var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await database.LockDecisionsAsync(cancellationToken).ConfigureAwait(false);
            var stored = await database.OwnRules.OrderBy(x => x.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
            var written = stored.Count(x => x.Source == null);
            // Those that wait for the second look do not count, because they are gone in a minute
            if (written + files.Count > RuleChecks.MaximumRules)
            {
                throw new RuleFileException($"There can be {RuleChecks.MaximumRules} rules. People wrote {written}, and the files have {files.Count}.");
            }

            // An older version lets people rename one, so two can have the same name. The one that is on is the one to keep
            var left = stored.Where(x => x.Source != null).OrderByDescending(x => x.IsOn).ToList();
            foreach (var (file, rule) in files)
            {
                if (left.Find(x => x.Name == rule.Name) is { } old)
                {
                    left.Remove(old);
                    Change(old, rule, file);
                }
                else
                {
                    Add(AuditLog.System, rule, GetMode(rule), file);
                }
            }

            foreach (var rule in left)
            {
                // Files can be copied one after the other, and the rule can be in one that comes later
                missing.Add(rule.Id);
                if (!directory.Missing.Contains(rule.Id))
                {
                    continue;
                }

                database.OwnRules.Remove(rule);
                audit.AddChange(AuditLog.System, "Deleted a rule", rule.Name, RuleJson.Describe(rule), null);
            }

            await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        directory.Missing = missing;
    }

    private void Add(string actor, RuleInFile rule, string mode, string? source)
    {
        var stored = new StoredRule
        {
            Id = Guid.CreateVersion7(),
            Name = rule.Name,
            Reason = rule.Reason,
            Mode = mode,
            Scope = RuleJson.Write(rule.Rule),
            Source = source,
            ChangedBy = actor,
            ChangedAt = clock.GetUtcNow(),
        };
        database.OwnRules.Add(stored);
        audit.AddChange(actor, "Created a rule", stored.Name, null, RuleJson.Describe(stored));
    }

    private void Change(StoredRule stored, RuleInFile rule, string file)
    {
        // Not a change of the rule, so nobody has to know
        stored.Source = file;
        var scope = RuleJson.Write(rule.Rule);
        var isOther = Normalize(stored.Scope) != scope;
        var mode = GetMode(rule);
        if (!isOther && (stored.Reason == rule.Reason) && (stored.Mode == mode))
        {
            return;
        }

        var before = RuleJson.Describe(stored);
        var action = (isOther, stored.Mode == mode, mode) switch
        {
            (_, false, StoredRule.On) => "Turned on a rule",
            (false, false, StoredRule.Off) => "Turned off a rule",
            (false, false, _) => "Set a rule to only count",
            _ => "Changed a rule",
        };
        (stored.Reason, stored.Mode, stored.Scope, stored.ChangedBy, stored.ChangedAt) = (rule.Reason, mode, scope, AuditLog.System, clock.GetUtcNow());
        audit.AddChange(AuditLog.System, action, stored.Name, before, RuleJson.Describe(stored));
    }

    // Whoever deploys the files runs the hub too, so a file can turn a rule on
    private static string GetMode(RuleInFile rule) => StoredRule.GetMode(rule.Mode ?? CheckMode.Count);

    // PostgreSQL sorts the fields
    private static string Normalize(string scope) => RuleJson.Read(scope) is { } known ? RuleJson.Write(known) : scope;
}
