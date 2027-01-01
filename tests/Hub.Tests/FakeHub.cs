using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.Tests;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>Adds to <see cref="FakeDependencyTrack"/> what the pages read: findings, violations of policies and the search for a component.</summary>
internal sealed class FakeHub : DelegatingHandler
{
    private readonly SemaphoreSlim _oneAtATime = new(1);

    public FakeHub()
        : base(new FakeDependencyTrack())
    {
    }

    public FakeDependencyTrack Server => (FakeDependencyTrack)InnerHandler!;

    public List<JsonObject> Findings { get; } = [];

    public List<JsonObject> Violations { get; } = [];

    /// <summary>By "source/number".</summary>
    public Dictionary<string, (JsonArray Aliases, List<JsonObject> Projects)> Vulnerabilities { get; } = [];

    /// <summary>The entries of NVD, by the number of the vulnerability.</summary>
    public Dictionary<string, JsonArray> Affected { get; } = [];

    /// <summary>The CVE numbers it has, and whether attackers use them. For those of Linux distributions, which are not connected to these.</summary>
    public Dictionary<string, bool> Attacked { get; } = [];

    /// <summary>How likely an attack on them is.</summary>
    public Dictionary<string, double> Likelihoods { get; } = [];

    /// <summary>The list of what attackers use was loaded.</summary>
    public bool KnowsExploited { get; set; } = true;

    public string LoadFailure { get; set; } = "404 for https://invented.example.com";

    /// <summary>The last load of each source of vulnerabilities. The status is null when it was never loaded.</summary>
    public Dictionary<string, (string? Status, bool IsEnabled)> Loads { get; } = new() { ["github"] = (null, false), ["nvd"] = ("COMPLETED", true), ["osv"] = ("COMPLETED", true) };

    /// <summary>Where a component is, by its id.</summary>
    public Dictionary<string, IReadOnlyList<string>> Files { get; } = [];

    /// <summary>What was asked, without the part before "/v1".</summary>
    public ConcurrentQueue<string> Paths { get; } = [];

    /// <summary>Answers instead of the fake when it returns something.</summary>
    public Func<HttpRequestMessage, HttpResponseMessage?> Override { get; set; } = _ => null;

    /// <summary>Every request waits for this.</summary>
    public Task Gate { get; set; } = Task.CompletedTask;

    /// <summary>The requests for this path wait too.</summary>
    public (string Path, Task Until)? Slow { get; set; }

    /// <summary>Gets the address of each request that waits because of <see cref="Slow"/>.</summary>
    public Action<Uri> Asked { get; set; } = _ => { };

    /// <summary>A request that was waiting was stopped.</summary>
    public bool IsGivenUp { get; set; }

    public JsonObject AddBuild(string classifier, string name, string version, bool latest = false, bool active = true, params string[] tags)
    {
        var project = Server.Add(name, version, latest, active, tags);
        project["classifier"] = classifier;
        project["lastBomImport"] = 1_767_225_600_000;
        project["lastVulnerabilityAnalysis"] = 1_767_225_700_000;
        Server.Components[GetId(project)] = [];
        return project;
    }

    public JsonObject AddComponent(JsonObject project, string name, string? version, string? purl)
    {
        var component = new JsonObject { ["uuid"] = Guid.NewGuid().ToString(), ["name"] = name, ["version"] = version, ["classifier"] = "LIBRARY", ["purl"] = purl };
        Server.Components[GetId(project)].Add(component);
        return component;
    }

    public JsonObject AddFinding(JsonObject project, JsonObject component, string number, string severity = "HIGH", double? score = 7.5, string source = "NVD", string? title = null, JsonObject? alias = null, bool isExploited = false, double? likelihood = null)
    {
        var place = component.DeepClone();
        place["project"] = GetId(project).ToString();
        var finding = new JsonObject
        {
            ["component"] = place,
            ["vulnerability"] = new JsonObject
            {
                ["uuid"] = $"{source}/{number}",
                ["source"] = source,
                ["vulnId"] = number,
                ["title"] = title,
                ["severity"] = severity,
                ["cvssV3BaseScore"] = score,
                ["isKev"] = isExploited,
                ["epssScore"] = likelihood,
                ["aliases"] = alias == null ? [] : new JsonArray(alias),
            },
            ["attribution"] = new JsonObject { ["analyzerIdentity"] = "internal", ["attributedOn"] = 1_767_225_600_000 },
            ["matrix"] = $"{GetId(project)}:{component["uuid"]}:{source}/{number}",
        };
        Findings.Add(finding);
        return finding;
    }

    public void AddViolation(JsonObject project, JsonObject component, string policy) =>
        Violations.Add(new JsonObject
        {
            ["uuid"] = Guid.NewGuid().ToString(),
            ["project"] = project.DeepClone(),
            ["component"] = component.DeepClone(),
            ["policyCondition"] = new JsonObject { ["policy"] = new JsonObject { ["name"] = policy } },
        });

    public static Guid GetId(JsonObject project) => Guid.Parse(project["uuid"]!.GetValue<string>());

    public static HttpResponseMessage Refuse(HttpStatusCode code, string body = "") => new(code) { Content = new StringContent(body) };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            if ((Slow is { } slow) && request.RequestUri!.AbsolutePath.EndsWith(slow.Path, StringComparison.Ordinal))
            {
                Asked(request.RequestUri);
                await slow.Until.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            IsGivenUp = true;
            throw;
        }

        await _oneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Paths.Enqueue(request.RequestUri!.PathAndQuery["/api".Length..]);
            return Override(request) ?? Answer(request.RequestUri) ?? await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    private HttpResponseMessage? Answer(Uri uri)
    {
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        var path = uri.AbsolutePath["/api".Length..];

        return path switch
        {
            "/v1/finding" => GetPage(Findings, query),
            "/v1/violation" => GetPage(Violations, query, x => (x["project"]?["uuid"]?.GetValue<string>(), x["component"]?["name"]?.GetValue<string>(), x["component"]?["version"]?.GetValue<string>())),
            "/v1/component/identity" => GetPage(Search(query), query),
            "/v2/vulns/NVD/CVE-2021-44228/kev-assertions" => Answer(new JsonObject { ["items"] = KnowsExploited ? new JsonArray(new JsonObject { ["asserter"] = "cisa" }) : new JsonArray() }),
            "/v2/extension-points/vuln-data-source/extensions" => Answer(new JsonObject { ["items"] = new JsonArray([.. Loads.Select(x => new JsonObject { ["name"] = x.Key })]) }),
            _ when path.StartsWith("/v2/extension-points/vuln-data-source/", StringComparison.Ordinal) => Answer(new JsonObject { ["config"] = new JsonObject { ["enabled"] = Loads[path.Split('/')[5]].IsEnabled } }),
            _ when path.StartsWith("/v2/vuln-data-sources/", StringComparison.Ordinal) => Loads[path.Split('/')[3]].Status is { } status ? Answer(new JsonObject { ["status"] = status, ["completed_at"] = 1767225600000, ["failure_reason"] = LoadFailure }) : Refuse(HttpStatusCode.NotFound),
            _ when path.EndsWith("/property", StringComparison.Ordinal) => Answer(new JsonArray([.. Files.GetValueOrDefault(path.Split('/')[3], []).Select(x => new JsonObject { ["groupName"] = "syft", ["propertyName"] = "location:0:path", ["propertyValue"] = x })])),
            _ when path.StartsWith("/v1/vulnerability/source/", StringComparison.Ordinal) => GetVulnerability(path.Split('/'), query),
            _ => null,
        };
    }

    private List<JsonObject> Search(System.Collections.Specialized.NameValueCollection query)
    {
        bool Matches(JsonObject component) =>
            query["purl"] is { } purl ? component["purl"]?.GetValue<string>().StartsWith(purl, StringComparison.OrdinalIgnoreCase) == true
            : component["name"]!.GetValue<string>().Contains(query["name"]!, StringComparison.OrdinalIgnoreCase) && (query["group"] == null || component["group"]?.GetValue<string>() == query["group"]);

        return [.. Server.Projects
            .Where(x => x["active"]!.GetValue<bool>())
            .SelectMany(x => Server.Components.GetValueOrDefault(GetId(x), []).Where(Matches).Select(c =>
            {
                var found = (JsonObject)c.DeepClone();
                found["project"] = x.DeepClone();
                return found;
            }))];
    }

    // /v1/vulnerability/source/<source>/vuln/<number>[/projects]
    private HttpResponseMessage GetVulnerability(string[] parts, System.Collections.Specialized.NameValueCollection query) =>
        (parts is [_, _, _, _, "NVD", _, var number]) && Affected.TryGetValue(number, out var affected) ? Answer(new JsonObject { ["vulnId"] = number, ["affectedComponents"] = affected.DeepClone() })
        : (parts is [_, _, _, _, "NVD", _, var cve]) && Attacked.TryGetValue(cve, out var isAttacked)
            ? Answer(new JsonObject { ["vulnId"] = cve, ["isKev"] = isAttacked, ["epssScore"] = Likelihoods.TryGetValue(cve, out var likelihood) ? likelihood : null, ["aliases"] = Vulnerabilities.GetValueOrDefault($"NVD/{cve}").Aliases?.DeepClone() })
        : !Vulnerabilities.TryGetValue($"{parts[4]}/{parts[6]}", out var record) ? Refuse(HttpStatusCode.NotFound, "The vulnerability could not be found.")
        : parts.Length > 7 ? GetPage([.. record.Projects.Where(x => (query["excludeInactive"] == "false") || x["active"]!.GetValue<bool>())], query)
        : Answer(new JsonObject { ["vulnId"] = parts[6], ["aliases"] = record.Aliases.DeepClone() });

    private static HttpResponseMessage GetPage(List<JsonObject> items, System.Collections.Specialized.NameValueCollection query, Func<JsonObject, object?>? getOrder = null)
    {
        var size = int.Parse(query["pageSize"]!, CultureInfo.InvariantCulture);
        // Without a function, the order of the hub is always the same
        var page = FakeDependencyTrack.GetPage(items, int.Parse(query["pageNumber"]!, CultureInfo.InvariantCulture), size, (getOrder == null) || (query["sortName"] != null), getOrder ?? (x => x));
        var response = Answer(new JsonArray([.. page.Select(x => x.DeepClone())]));
        response.Headers.Add("X-Total-Count", items.Count.ToString(CultureInfo.InvariantCulture));
        return response;
    }

    private static HttpResponseMessage Answer(JsonNode body) => new(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _oneAtATime.Dispose();
        }

        base.Dispose(disposing);
    }
}
