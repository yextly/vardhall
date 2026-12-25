using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Yextly.Vardhall.Collector.Tests;

/// <summary>Answers like Dependency-Track 5.2.3: a change replaces all tags, and resets isLatest and active when they are left out.</summary>
internal sealed class FakeDependencyTrack : HttpMessageHandler
{
    public List<JsonObject> Projects { get; } = [];

    public List<HttpRequestMessage> Requests { get; } = [];

    /// <summary>Answers instead of the fake when it returns something.</summary>
    public Func<HttpRequestMessage, HttpResponseMessage?> Override { get; set; } = _ => null;

    public JsonObject Add(string name, string version, bool latest = false, bool active = true, params string[] tags)
    {
        var project = new JsonObject
        {
            ["uuid"] = Guid.NewGuid().ToString(),
            ["name"] = name,
            ["version"] = version,
            ["classifier"] = "CONTAINER",
            ["isLatest"] = latest,
            ["active"] = active,
            ["tags"] = new JsonArray([.. tags.Select(x => new JsonObject { ["name"] = x })]),
        };
        Projects.Add(project);
        return project;
    }

    public static IEnumerable<string> GetTags(JsonObject project) => project["tags"]!.AsArray().Select(x => x!["name"]!.GetValue<string>());

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        if (Override(request) is { } response)
        {
            return response;
        }

        var path = request.RequestUri!.AbsolutePath;
        if (path == "/api/v1/project")
        {
            var query = request.RequestUri.Query.TrimStart('?').Split('&').Select(x => x.Split('=')).ToDictionary(x => x[0], x => x[1]);
            var size = int.Parse(query["pageSize"], null);
            var page = Projects.Skip((int.Parse(query["pageNumber"], null) - 1) * size).Take(size);
            return Answer(new JsonArray([.. page.Select(x => x.DeepClone())]), Projects.Count);
        }

        var project = Projects.Single(x => path == $"/api/v1/project/{x["uuid"]}");
        if (request.Method == HttpMethod.Patch)
        {
            var change = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false))!;
            project["isLatest"] = change["isLatest"]?.GetValue<bool>() ?? false;
            project["active"] = change["active"]?.GetValue<bool>() ?? true;
            project["tags"] = change["tags"]?.DeepClone() ?? project["tags"]!.DeepClone();
        }

        return Answer(project.DeepClone());
    }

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
