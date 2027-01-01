using System.Text.Json;
using System.Text.Json.Nodes;

namespace Yextly.Vardhall.Collector.Settings;

/// <summary>How the hub has to be configured, from a file kept in version control.</summary>
internal sealed record HubSettings
{
    private const string RetentionType = "maintenance/projects.retention.type";

    private static readonly string[] _sections = ["registries", "properties", "extensions", "policies"];
    private static readonly string[] _retentionTypes = ["AGE", "VERSIONS", ""];
    private static readonly string[] _states = ["INFO", "WARN", "FAIL"];

    /// <summary>The package registries that the hub may ask, such as "npm/npm-public-registry". All others are switched off.</summary>
    public required IReadOnlySet<string> Registries { get; init; }

    /// <summary>Values by "group/name", in the order of the file.</summary>
    public required IReadOnlyList<KeyValuePair<string, string>> Properties { get; init; }

    /// <summary>Settings by "extension point/extension". Those not listed stay as they are.</summary>
    public required IReadOnlyList<KeyValuePair<string, JsonObject>> Extensions { get; init; }

    public required IReadOnlyList<HubPolicy> Policies { get; init; }

    public static HubSettings Read(byte[] content)
    {
        try
        {
            var file = JsonNode.Parse(content, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowDuplicateProperties = false }) as JsonObject
                ?? throw new CollectionException("The settings are not a JSON object.");

            if (file.Select(x => x.Key).FirstOrDefault(x => !_sections.Contains(x)) is { } unknown)
            {
                throw new CollectionException($"The section \"{unknown}\" is not known. Use {string.Join(", ", _sections)}.");
            }

            // Not optional: with the defaults of Dependency-Track, the name of every internal package goes to public registries
            var registries = file["registries"] as JsonArray ?? throw new CollectionException("The section \"registries\" is missing. Use [] to ask no package registry.");

            List<KeyValuePair<string, JsonObject>> extensions = [.. GetSection(file, "extensions").Select(x => KeyValuePair.Create(CheckKey(x.Key), x.Value as JsonObject ?? throw new CollectionException($"The settings of {x.Key} are not a JSON object.")))];
            return new HubSettings
            {
                Registries = registries.Select(x => CheckKey(x!.GetValue<string>())).ToHashSet(StringComparer.OrdinalIgnoreCase),
                Properties = [.. GetSection(file, "properties").Select(x => KeyValuePair.Create(CheckKey(x.Key), CheckRetention(x.Key, GetScalar(x.Key, x.Value))))],
                Extensions = extensions,
                Policies = [.. GetSection(file, "policies").Select(x => ReadPolicy(x.Key, x.Value, extensions))],
            };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or NullReferenceException)
        {
            throw new CollectionException($"The settings cannot be read: {ex.Message}", ex);
        }
    }

    private static JsonObject GetSection(JsonObject file, string name) => file[name] switch
    {
        null => [],
        JsonObject section => section,
        _ => throw new CollectionException($"The section \"{name}\" is not a JSON object."),
    };

    private static string CheckKey(string key)
    {
        var parts = key.Split('/');
        return (parts.Length == 2) && parts.All(x => !string.IsNullOrWhiteSpace(x)) ? key : throw new CollectionException($"\"{key}\" has to have two parts, such as group/name.");
    }

    // Dependency-Track keeps every value as text
    private static string GetScalar(string key, JsonNode? value) => value?.GetValueKind() switch
    {
        JsonValueKind.String => value.GetValue<string>(),
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.ToJsonString(),
        _ => throw new CollectionException($"The value of {key} has to be a text, a number, true or false."),
    };

    // Dependency-Track accepts any text, and with one it does not know it deletes by the number of versions instead of the age
    private static string CheckRetention(string key, string value) => (key != RetentionType) || _retentionTypes.Contains(value)
        ? value
        : throw new CollectionException($"The value of {key} has to be AGE, VERSIONS or empty.");

    private static HubPolicy ReadPolicy(string name, JsonNode? value, IReadOnlyList<KeyValuePair<string, JsonObject>> extensions)
    {
        var state = value?["state"]?.GetValue<string>();
        var expression = value?["expression"]?.GetValue<string>();

        return !string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(expression) && _states.Contains(state)
            ? new HubPolicy { Name = name.Trim(), State = state!, Expression = ComparedPackages.Insert(expression.Trim(), extensions) }
            : throw new CollectionException($"The policy \"{name}\" needs an expression, and a state that is {string.Join(", ", _states)}.");
    }
}
