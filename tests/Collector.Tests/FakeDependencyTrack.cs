using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Yextly.Vardhall.Collector.Tests;

/// <summary>Answers like Dependency-Track 5.2.3: a change replaces all tags, and resets isLatest and active when they are left out.</summary>
internal sealed class FakeDependencyTrack : HttpMessageHandler
{
    public static readonly Guid Token = new("018f3f5e-5d0a-7c44-9f3b-5a7c1f0e2d11");

    public List<JsonObject> Projects { get; } = [];

    public List<HttpRequestMessage> Requests { get; } = [];

    /// <summary>The SBOMs received, uncompressed.</summary>
    public List<byte[]> Uploads { get; } = [];

    /// <summary>What the hub says about an import, one answer for each question. The last one is repeated.</summary>
    public Queue<string?> ImportStates { get; } = new(["COMPLETED"]);

    /// <summary>Answers instead of the fake when it returns something.</summary>
    public Func<HttpRequestMessage, HttpResponseMessage?> Override { get; set; } = _ => null;

    /// <summary>Without a field to sort by, two items that are equal for the hub change places when a page starts between them.</summary>
    public static IEnumerable<JsonObject> GetPage(IReadOnlyList<JsonObject> items, int number, int size, bool isSorted, Func<JsonObject, object?> getOrder)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(getOrder);

        var start = (number - 1) * size;
        var page = items.Skip(start).Take(size).ToList();
        if (!isSorted && (start > 0) && (page.Count > 0) && Equals(getOrder(items[start - 1]), getOrder(page[0])))
        {
            page[0] = items[start - 1];
        }

        return page;
    }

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

    /// <summary>A bundle, stored like the hub does: one flat list, where each container names its applications.</summary>
    public JsonObject AddBundle(string name, string version, params (string Name, string Version, (string Name, string Version)[] Applications)[] containers)
    {
        var project = Add(name, version);
        project["classifier"] = "PLATFORM";
        project["lastBomImport"] = 1;

        var components = new List<JsonObject>();
        JsonObject Find(string classifier, string component, string componentVersion)
        {
            var found = components.Find(x => (x["classifier"]!.GetValue<string>() == classifier) && (x["name"]!.GetValue<string>() == component) && (x["version"]!.GetValue<string>() == componentVersion));
            if (found == null)
            {
                found = new JsonObject { ["uuid"] = Guid.NewGuid().ToString(), ["classifier"] = classifier, ["name"] = component, ["version"] = componentVersion };
                components.Add(found);
            }

            return found;
        }

        foreach (var container in containers)
        {
            var links = new JsonArray([.. container.Applications.Select(x => Find("APPLICATION", x.Name, x.Version)).Select(x => new JsonObject { ["uuid"] = x["uuid"]!.DeepClone(), ["objectType"] = "COMPONENT" })]);
            var item = Find("CONTAINER", container.Name, container.Version);
            if (links.Count > 0)
            {
                item["directDependencies"] = links.ToJsonString();
            }
        }

        Components[Guid.Parse(project["uuid"]!.GetValue<string>())] = components;
        return project;
    }

    /// <summary>The content of each bundle.</summary>
    public Dictionary<Guid, List<JsonObject>> Components { get; } = [];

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

        const string ComponentsOf = "/api/v1/component/project/";
        if (path.StartsWith(ComponentsOf, StringComparison.Ordinal))
        {
            var query = request.RequestUri.Query.TrimStart('?').Split('&').Select(x => x.Split('=')).ToDictionary(x => x[0], x => x[1]);
            var size = int.Parse(query["pageSize"], null);
            if (!Components.TryGetValue(Guid.Parse(path[ComponentsOf.Length..]), out var components))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("The project could not be found.") };
            }

            var page = GetPage(components, int.Parse(query["pageNumber"], null), size, query.ContainsKey("sortName"), x => (x["name"]?.GetValue<string>(), x["version"]?.GetValue<string>()));
            return Answer(new JsonArray([.. page.Select(x => x.DeepClone())]), components.Count);
        }

        if (path == "/api/v1/project/lookup")
        {
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
            var found = Projects.Find(x => (x["name"]!.GetValue<string>() == query["name"]) && (x["version"]!.GetValue<string>() == query["version"]));
            return found == null ? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("The project could not be found.") } : Answer(found.DeepClone());
        }

        if (path == "/api/v1/bom")
        {
            return Answer(await UploadAsync((MultipartFormDataContent)request.Content!, cancellationToken).ConfigureAwait(false));
        }

        if (path == $"/api/v1/bom/token/{Token}")
        {
            var state = ImportStates.Count > 1 ? ImportStates.Dequeue() : ImportStates.Peek();
            return Answer(state == null ? new JsonObject { ["processing"] = false } : new JsonObject { ["processing"] = state is "PENDING" or "RUNNING", ["status"] = state });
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

    // isLatest counts only for a new project, and takes the mark away from the earlier one. The key may change projects, so the tags replace those of an old project
    private async Task<JsonObject> UploadAsync(MultipartFormDataContent form, CancellationToken cancellationToken)
    {
        var parts = form.ToDictionary(x => x.Headers.ContentDisposition!.Name!.Trim('"'));
        async Task<string> Read(string name) => await parts[name].ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var (name, version, latest) = (await Read("projectName").ConfigureAwait(false), await Read("projectVersion").ConfigureAwait(false), await Read("isLatest").ConfigureAwait(false) == "true");

        Assert.Equal("true", await Read("autoCreate").ConfigureAwait(false));
        Assert.Equal("application/gzip", parts["bom"].Headers.ContentType!.MediaType);
        var tags = parts.ContainsKey("projectTags") ? (await Read("projectTags").ConfigureAwait(false)).Split(',') : [];
        Assert.Equal(tags.Length > 0 ? 6 : 5, parts.Count);

        using var content = new MemoryStream();
        using (var gzip = new GZipStream(await parts["bom"].ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), CompressionMode.Decompress))
        {
            await gzip.CopyToAsync(content, cancellationToken).ConfigureAwait(false);
        }

        Uploads.Add(content.ToArray());

        if (Projects.Find(x => (x["name"]!.GetValue<string>() == name) && (x["version"]!.GetValue<string>() == version)) is { } existing)
        {
            if (tags.Length > 0)
            {
                existing["tags"] = new JsonArray([.. tags.Select(x => new JsonObject { ["name"] = x })]);
            }
        }
        else
        {
            foreach (var other in Projects.Where(x => latest && (x["name"]!.GetValue<string>() == name)))
            {
                other["isLatest"] = false;
            }

            var added = Add(name, version, latest, tags: tags);
            if (JsonNode.Parse(content.ToArray())!["metadata"]?["component"]?["type"]?.GetValue<string>() == "device")
            {
                (added["classifier"], added["lastBomImport"]) = ("DEVICE", 1_767_225_600_000);
            }
        }

        return new JsonObject { ["token"] = Token.ToString() };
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
