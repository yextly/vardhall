using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Collector.Settings;

/// <summary>Finds what has to change in Dependency-Track 5 to match the settings. What the settings do not name stays as it is.</summary>
internal sealed class HubConfigurator
{
    private static readonly JsonSerializerOptions _readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly DependencyTrackClient _client;

    /// <param name="client">The key needs the permissions SYSTEM_CONFIGURATION_READ and _UPDATE, and POLICY_MANAGEMENT_READ, _CREATE and _UPDATE.</param>
    public HubConfigurator(DependencyTrackClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    /// <summary>Only reads. The registries come first, because they send names to others until they are off.</summary>
    public async Task<IReadOnlyList<HubChange>> PlanAsync(HubSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return
        [
            .. await PlanRegistriesAsync(settings.Registries, cancellationToken).ConfigureAwait(false),
            .. await PlanPropertiesAsync(settings.Properties, cancellationToken).ConfigureAwait(false),
            .. await PlanExtensionsAsync(settings.Extensions, cancellationToken).ConfigureAwait(false),
            .. await PlanPoliciesAsync(settings.Policies, cancellationToken).ConfigureAwait(false),
        ];
    }

    private async Task<List<HubChange>> PlanRegistriesAsync(IReadOnlySet<string> allowed, CancellationToken cancellationToken)
    {
        var registries = await _client.GetListAsync("/v1/repository", cancellationToken).ConfigureAwait(false);
        var names = registries.Select(x => $"{GetRequired(x, "type")}/{GetRequired(x, "identifier")}").ToList();

        if (allowed.FirstOrDefault(x => !names.Contains(x, StringComparer.OrdinalIgnoreCase)) is { } unknown)
        {
            throw new HubException($"Dependency-Track has no registry {unknown}. It has {string.Join(", ", names)}.");
        }

        var changes = new List<HubChange>();
        foreach (var (registry, name) in registries.Zip(names))
        {
            var isAllowed = allowed.Contains(name);
            if (GetFlag(registry, "enabled") != isAllowed)
            {
                // The hub replaces everything, so the rest is sent back as it was
                var content = Copy(registry, "uuid", "url", "internal", "authenticationRequired", "username", "password");
                content["enabled"] = isAllowed;
                changes.Add(CreateChange($"Registry {name}: {(isAllowed ? "on" : "off")}", HttpMethod.Post, "/v1/repository", content));
            }
        }

        return changes;
    }

    private async Task<List<HubChange>> PlanPropertiesAsync(IReadOnlyList<KeyValuePair<string, string>> wanted, CancellationToken cancellationToken)
    {
        var changes = new List<HubChange>();
        if (wanted.Count == 0)
        {
            return changes;
        }

        var (body, _) = await _client.SendAsync(HttpMethod.Get, "/v1/configProperty", null, cancellationToken).ConfigureAwait(false);
        var properties = (body as JsonArray ?? throw new HubException("The list of properties is not a list."))
            .OfType<JsonObject>()
            .ToLookup(x => $"{GetRequired(x, "groupName")}/{GetRequired(x, "propertyName")}", StringComparer.Ordinal);
        if (properties.FirstOrDefault(x => x.Count() > 1) is { } twice)
        {
            throw new HubException($"Dependency-Track lists {twice.Key} twice.");
        }

        var current = properties.ToDictionary(x => x.Key, x => (Value: DependencyTrackClient.GetText(x.Single(), "propertyValue"), Type: DependencyTrackClient.GetText(x.Single(), "propertyType")), StringComparer.Ordinal);

        foreach (var (key, value) in wanted)
        {
            if (!current.TryGetValue(key, out var old))
            {
                throw new HubException($"Dependency-Track has no property {key}.");
            }

            // The hub takes any other text as false, without an error
            if ((old.Type == "BOOLEAN") && (value is not ("true" or "false")))
            {
                throw new HubException($"The value of {key} has to be true or false.");
            }

            if (old.Value != value)
            {
                var parts = key.Split('/');
                var content = new JsonObject { ["groupName"] = parts[0], ["propertyName"] = parts[1], ["propertyValue"] = value };
                changes.Add(CreateChange($"{key}: {old.Value ?? "nothing"} -> {value}", HttpMethod.Post, "/v1/configProperty", content));
            }
        }

        return changes;
    }

    private async Task<List<HubChange>> PlanExtensionsAsync(IReadOnlyList<KeyValuePair<string, JsonObject>> wanted, CancellationToken cancellationToken)
    {
        var changes = new List<HubChange>();

        foreach (var (key, settings) in wanted)
        {
            var parts = key.Split('/');
            var path = $"/v2/extension-points/{Uri.EscapeDataString(parts[0])}/extensions/{Uri.EscapeDataString(parts[1])}/config";
            var (body, _) = await _client.SendAsync(HttpMethod.Get, path, null, cancellationToken).ConfigureAwait(false);
            var config = (body as JsonObject)?["config"] as JsonObject ?? throw new HubException($"The settings of {key} cannot be read.");
            await CheckNamesAsync(key, path, settings, cancellationToken).ConfigureAwait(false);
            var differences = settings.Where(x => !IsSame(config[x.Key], x.Value)).ToList();

            if (differences.Count > 0)
            {
                var description = string.Join(", ", differences.Select(x => $"{x.Key} {Show(config[x.Key])} -> {Show(x.Value)}"));
                var content = (JsonObject)config.DeepClone();
                foreach (var (name, value) in differences)
                {
                    content[name] = value?.DeepClone();
                }

                changes.Add(CreateChange($"{key}: {description}", HttpMethod.Put, path, new JsonObject { ["config"] = content }));
            }
        }

        return changes;
    }

    // The hub stores a name it does not know, and never uses it. The present settings prove nothing, because an earlier run may have added it
    private async Task CheckNamesAsync(string key, string path, JsonObject settings, CancellationToken cancellationToken)
    {
        var (body, _) = await _client.SendAsync(HttpMethod.Get, $"{path}-schema", null, cancellationToken).ConfigureAwait(false);
        var known = (body as JsonObject)?["properties"] as JsonObject ?? throw new HubException($"The names of the settings of {key} cannot be read.");

        if (settings.Select(x => x.Key).FirstOrDefault(x => !known.ContainsKey(x)) is { } unknown)
        {
            throw new HubException($"{key} has no setting \"{unknown}\". It has {string.Join(", ", known.Select(x => x.Key))}.");
        }
    }

    private async Task<List<HubChange>> PlanPoliciesAsync(IReadOnlyList<HubPolicy> wanted, CancellationToken cancellationToken)
    {
        var changes = new List<HubChange>();
        if (wanted.Count == 0)
        {
            return changes;
        }

        var current = await _client.GetListAsync("/v1/policy", cancellationToken).ConfigureAwait(false);
        foreach (var policy in wanted)
        {
            var existing = current.FirstOrDefault(x => DependencyTrackClient.GetText(x, "name") == policy.Name);
            if (existing == null)
            {
                changes.Add(new HubChange { Description = $"Policy \"{policy.Name}\": new", ApplyAsync = x => CreateAsync(policy, x) });
                continue;
            }

            var conditions = (existing["policyConditions"] as JsonArray ?? []).OfType<JsonObject>().ToList();
            if (conditions.Count > 1)
            {
                throw new HubException($"The policy \"{policy.Name}\" was changed by hand and has {conditions.Count} conditions. Leave one, or rename it.");
            }

            if (IsLimited(existing))
            {
                throw new HubException($"The policy \"{policy.Name}\" was changed by hand and does not cover all projects. Remove its projects, its tags and the limit to the latest version, or rename it.");
            }

            if (DependencyTrackClient.GetText(existing, "violationState") != policy.State)
            {
                var changed = (JsonObject)existing.DeepClone();
                changed["violationState"] = policy.State;
                changes.Add(CreateChange($"Policy \"{policy.Name}\": state {policy.State}", HttpMethod.Post, "/v1/policy", changed));
            }

            // Without a condition, an earlier run stopped halfway
            if (conditions.Count == 0)
            {
                changes.Add(new HubChange { Description = $"Policy \"{policy.Name}\": expression", ApplyAsync = x => AddConditionAsync(GetRequired(existing, "uuid"), policy, x) });
            }
            else if ((CreateCondition(policy) is var condition) && condition.Any(x => !JsonNode.DeepEquals(conditions[0][x.Key], x.Value)))
            {
                condition["uuid"] = GetRequired(conditions[0], "uuid");
                changes.Add(CreateChange($"Policy \"{policy.Name}\": expression", HttpMethod.Post, "/v1/policy/condition", condition));
            }
        }

        return changes;
    }

    private async Task CreateAsync(HubPolicy policy, CancellationToken cancellationToken)
    {
        var created = await _client.SendJsonAsync(HttpMethod.Put, "/v1/policy", new JsonObject { ["name"] = policy.Name, ["operator"] = "ANY", ["violationState"] = policy.State }, cancellationToken).ConfigureAwait(false);
        await AddConditionAsync(GetRequired(created, "uuid"), policy, cancellationToken).ConfigureAwait(false);
    }

    private Task<JsonNode?> AddConditionAsync(string uuid, HubPolicy policy, CancellationToken cancellationToken) =>
        _client.SendJsonAsync(HttpMethod.Put, $"/v1/policy/{uuid}/condition", CreateCondition(policy), cancellationToken);

    private HubChange CreateChange(string description, HttpMethod method, string path, JsonObject content) =>
        new() { Description = description, ApplyAsync = x => _client.SendJsonAsync(method, path, content, x) };

    private static JsonObject CreateCondition(HubPolicy policy) =>
        new() { ["subject"] = "EXPRESSION", ["operator"] = "MATCHES", ["value"] = policy.Expression, ["violationType"] = "OPERATIONAL" };

    private static bool IsLimited(JsonObject policy) =>
        (policy["projects"] is JsonArray { Count: > 0 }) || (policy["tags"] is JsonArray { Count: > 0 }) || JsonNode.DeepEquals(policy["onlyLatestProjectVersion"], true);

    private static JsonObject Copy(JsonObject source, params string[] names) => new(names.Select(x => KeyValuePair.Create(x, source[x]?.DeepClone())));

    // The order of a list has no meaning in these settings, and the hub may change it
    private static bool IsSame(JsonNode? current, JsonNode? wanted) => (current is JsonArray a) && (wanted is JsonArray b)
        ? a.Select(Show).ToHashSet(StringComparer.Ordinal).SetEquals(b.Select(Show))
        : JsonNode.DeepEquals(current, wanted);

    private static string Show(JsonNode? value) => value?.ToJsonString(_readable) ?? "nothing";

    private static string GetRequired(JsonNode? item, string name) =>
        DependencyTrackClient.GetText(item, name) ?? throw new HubException($"Dependency-Track did not send \"{name}\". Is this Dependency-Track 5?");

    private static bool GetFlag(JsonObject item, string name) =>
        (item[name] as JsonValue)?.TryGetValue<bool>(out var value) == true ? value : throw new HubException($"Dependency-Track did not send \"{name}\". Is this Dependency-Track 5?");
}
