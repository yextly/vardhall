using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Rules;

/// <summary>Reads and writes what a rule does.</summary>
internal static class RuleJson
{
    // The page shows it as text, so nothing has to be written as a code
    private static readonly JsonSerializerOptions _readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Write(RuleScope scope) => JsonSerializer.Serialize(scope, RuleJsonContext.Default.RuleScope);

    /// <returns>Null when this version does not know all of it, or no instance would accept it in the form.</returns>
    public static RuleScope? Read(string text)
    {
        try
        {
            return JsonSerializer.Deserialize(text, RuleJsonContext.Default.RuleScope) is { } scope && (RuleChecks.Find(scope, RuleChecks.HighestUrgentPercent).Count == 0) ? scope : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <returns>Null when the request says something that nobody knows, or says it twice.</returns>
    public static Task<OwnRuleRequest?> ReadRequestAsync(HttpRequest request, CancellationToken cancellationToken) => ReadAsync(request, RuleJsonContext.Default.OwnRuleRequest, cancellationToken);

    /// <returns>Null for the same reasons.</returns>
    public static Task<RuleScope?> ReadScopeAsync(HttpRequest request, CancellationToken cancellationToken) => ReadAsync(request, RuleJsonContext.Default.RuleScope, cancellationToken);

    /// <summary>The whole rule for the audit log, also when nobody can read it.</summary>
    /// <remarks>PostgreSQL sorts the fields. What can be read is written again, so before and after have the same order.</remarks>
    public static string Describe(StoredRule rule) =>
        CreateNode(rule).ToJsonString(_readable);

    /// <summary>The same as a part of a file.</summary>
    public static JsonNode CreateNode(StoredRule rule) =>
        new JsonObject { ["name"] = rule.Name, ["reason"] = rule.Reason, ["mode"] = rule.Mode, ["rule"] = JsonNode.Parse(Read(rule.Scope) is { } scope ? Write(scope) : rule.Scope) };

    private static async Task<T?> ReadAsync<T>(HttpRequest request, JsonTypeInfo<T> type, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            return await JsonSerializer.DeserializeAsync(request.Body, type, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
