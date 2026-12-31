using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Yextly.Vardhall.Collector.Tests;

/// <summary>Stores settings like Dependency-Track 5.2.3: a change of a registry, an extension or a policy replaces all of it.</summary>
internal sealed class FakeHubSettings : HttpMessageHandler
{
    public List<JsonObject> Registries { get; } = [CreateRegistry("NPM", "npm-public-registry"), CreateRegistry("NUGET", "nuget-gallery")];

    public bool HasEachPropertyTwice { get; set; }

    public Dictionary<string, string?> Properties { get; } = new() { ["maintenance/days"] = "90", ["maintenance/type"] = null };

    public Dictionary<string, JsonObject> Extensions { get; } = new()
    {
        ["source/osv"] = new() { ["enabled"] = false, ["ecosystems"] = new JsonArray("npm", "Go"), ["url"] = "https://osv.example.com" },
    };

    /// <summary>Like the real one, the fake stores a boolean property as false when it is anything but true.</summary>
    public HashSet<string> Booleans { get; } = ["other/flag"];

    public List<JsonObject> Policies { get; } = [];

    public List<(HttpMethod Method, string Path)> Changes { get; } = [];

    public HashSet<string> Keys { get; } = [];

    /// <summary>Answers instead of the fake when it returns something.</summary>
    public Func<HttpRequestMessage, HttpResponseMessage?> Override { get; set; } = _ => null;

    public static JsonObject CreateRegistry(string type, string name, bool enabled = true) => new()
    {
        ["type"] = type,
        ["identifier"] = name,
        ["url"] = $"https://{name}.example.com",
        ["enabled"] = enabled,
        ["internal"] = false,
        ["authenticationRequired"] = true,
        ["username"] = "reader",
        ["password"] = "name-of-a-secret",
        ["uuid"] = Guid.NewGuid().ToString(),
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Keys.UnionWith(request.Headers.Authorization is { } session ? [session.ToString()] : request.Headers.GetValues("X-Api-Key"));
        if (Override(request) is { } response)
        {
            return response;
        }

        var path = request.RequestUri!.AbsolutePath["/api".Length..];
        if (request.Method == HttpMethod.Get)
        {
            return path switch
            {
                "/v1/repository" => Answer(ToArray(Registries), Registries.Count),
                "/v1/policy" => Answer(ToArray(Policies), Policies.Count),
                "/v1/configProperty" => Answer(ToArray(Properties.Select(x => new JsonObject { ["groupName"] = x.Key.Split('/')[0], ["propertyName"] = x.Key.Split('/')[1], ["propertyValue"] = x.Value, ["propertyType"] = Booleans.Contains(x.Key) ? "BOOLEAN" : "STRING" }).SelectMany(x => HasEachPropertyTwice ? [x, (JsonObject)x.DeepClone()] : (JsonObject[])[x]))),
                _ when path.EndsWith("-schema", StringComparison.Ordinal) && Extensions.ContainsKey(GetExtension(path)) =>
                    Answer(new JsonObject { ["properties"] = new JsonObject { ["enabled"] = new JsonObject(), ["ecosystems"] = new JsonObject(), ["url"] = new JsonObject(), ["optional"] = new JsonObject() } }),
                _ => Extensions.TryGetValue(GetExtension(path), out var config) ? Answer(new JsonObject { ["config"] = config.DeepClone() }) : new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        }

        Changes.Add((request.Method, path));
        var content = (JsonObject)JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false))!;
        return Change(request.Method, path, content);
    }

    private HttpResponseMessage Change(HttpMethod method, string path, JsonObject content)
    {
        switch (path)
        {
            case "/v1/repository":
                var index = Registries.FindIndex(x => HasUuid(x, content));
                content["type"] = Registries[index]["type"]!.DeepClone();
                content["identifier"] = Registries[index]["identifier"]!.DeepClone();
                Registries[index] = content;
                return Answer(content.DeepClone());

            case "/v1/configProperty":
                Properties[$"{content["groupName"]}/{content["propertyName"]}"] = content["propertyValue"]!.GetValue<string>();
                return Answer(content.DeepClone());

            case "/v1/policy" when method == HttpMethod.Put:
                content["uuid"] = Guid.NewGuid().ToString();
                Policies.Add(content);
                return Answer(content.DeepClone());

            case "/v1/policy":
                Policies.Single(x => HasUuid(x, content))["violationState"] = content["violationState"]!.DeepClone();
                return Answer(content.DeepClone());

            case "/v1/policy/condition":
                Policies.Single(x => HasUuid(x["policyConditions"]![0]!, content))["policyConditions"] = new JsonArray(content.DeepClone());
                return Answer(content.DeepClone());

            case var _ when path.StartsWith("/v1/policy/", StringComparison.Ordinal):
                content["uuid"] = Guid.NewGuid().ToString();
                Policies.Single(x => path == $"/v1/policy/{x["uuid"]}/condition")["policyConditions"] = new JsonArray(content.DeepClone());
                return Answer(content.DeepClone());

            default:
                Extensions[GetExtension(path)] = (JsonObject)content["config"]!.DeepClone();
                return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
    }

    private static bool HasUuid(JsonNode item, JsonObject other) => item["uuid"]!.GetValue<string>() == other["uuid"]!.GetValue<string>();

    // /v2/extension-points/<point>/extensions/<name>/config
    private static string GetExtension(string path) => $"{path.Split('/')[3]}/{path.Split('/')[5]}";

    private static JsonArray ToArray(IEnumerable<JsonObject> items) => new([.. items.Select(x => x.DeepClone())]);

    private static HttpResponseMessage Answer(JsonNode body, int? total = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        if (total != null)
        {
            response.Headers.Add("X-Total-Count", total.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        return response;
    }
}
