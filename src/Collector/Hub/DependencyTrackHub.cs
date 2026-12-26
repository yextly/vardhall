using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.Uploads;

namespace Yextly.Vardhall.Collector.Hub;

/// <summary>Reads and changes the projects of Dependency-Track 5 through its REST interface.</summary>
internal sealed class DependencyTrackHub : IHub
{
    private const int PageSize = 100;
    private const int MaximumReasonLength = 500;

    private readonly HttpClient _client;
    private readonly string _api;
    private readonly string _root;

    /// <param name="client">Must not follow redirects, or the key could be sent to another server.</param>
    /// <param name="address">The address of Dependency-Track, without "/api".</param>
    /// <param name="key">An API key. Marking builds needs VIEW_PORTFOLIO and PORTFOLIO_MANAGEMENT_UPDATE, uploading needs BOM_UPLOAD and PROJECT_CREATION_UPLOAD.</param>
    public DependencyTrackHub(HttpClient client, Uri address, string key)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(address);

        _client = client;
        _client.DefaultRequestHeaders.Add("X-Api-Key", key);
        _api = $"{address.AbsoluteUri.TrimEnd('/')}/api/v1";
        _root = $"{_api}/project";
    }

    public async Task<IReadOnlyList<HubProject>> GetProjectsAsync(CancellationToken cancellationToken)
    {
        var projects = new Dictionary<Guid, HubProject>();

        for (var page = 1; ; page++)
        {
            var (body, total) = await SendAsync(HttpMethod.Get, $"{_root}?excludeInactive=false&pageNumber={page}&pageSize={PageSize}", null, cancellationToken).ConfigureAwait(false);
            var items = body as JsonArray ?? throw new HubException("The list of projects is not a list.");

            foreach (var item in items)
            {
                var project = Parse(item);
                projects[project.Uuid] = project;
            }

            if ((items.Count == PageSize) && (projects.Count < total))
            {
                continue;
            }

            // A project that moved to another page while reading would be missed, and then treated as not in the hub
            return projects.Count == total ? [.. projects.Values] : throw new HubException($"Only {projects.Count} of {total} projects could be read. Try again.");
        }
    }

    public async Task UpdateAsync(Guid project, IReadOnlySet<string> tags, Func<string, bool> ownsTag, bool isActive, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tags);
        ArgumentNullException.ThrowIfNull(ownsTag);

        // Read again, because a tag or a newer build can have been added since the list was read. An upload in the moment between
        // this and the change is still possible, so uploads and this command must not run at the same time
        var (body, _) = await SendAsync(HttpMethod.Get, $"{_root}/{project}", null, cancellationToken).ConfigureAwait(false);
        var current = Parse(body);

        // Dependency-Track replaces the whole list of tags. It also resets isLatest and active when they are left out
        var change = new JsonObject
        {
            ["isLatest"] = current.IsLatest,
            ["active"] = isActive || current.IsLatest,
            ["tags"] = new JsonArray([.. current.Tags.Where(x => !ownsTag(x)).Concat(tags).Select(x => (JsonNode)new JsonObject { ["name"] = x })]),
        };
        using var content = new StringContent(change.ToJsonString(), Encoding.UTF8, "application/json");
        await SendAsync(HttpMethod.Patch, $"{_root}/{project}", content, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Guid> UploadAsync(SbomUpload upload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(upload);

        // Compressed, because a proxy in front of the hub often limits the size of a request
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(upload.Content.Span);
        }

        // Tags are left out: Dependency-Track would replace the ones that say where the build is in use
        using var form = new MultipartFormDataContent
        {
            { new StringContent("true"), "autoCreate" },
            { new StringContent(upload.Name), "projectName" },
            { new StringContent(upload.Version), "projectVersion" },
            { new StringContent(upload.IsLatest ? "true" : "false"), "isLatest" },
        };
        var file = new ByteArrayContent(compressed.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("application/gzip");
        form.Add(file, "bom", "sbom.json.gz");

        var (body, _) = await SendAsync(HttpMethod.Post, $"{_api}/bom", form, cancellationToken).ConfigureAwait(false);
        return Guid.TryParse(GetText(body, "token"), out var token) ? token : throw new HubException("The answer to the upload has no token. Is this Dependency-Track 5?");
    }

    public async Task<ImportState> GetImportStateAsync(Guid token, CancellationToken cancellationToken)
    {
        var (body, _) = await SendAsync(HttpMethod.Get, $"{_api}/bom/token/{token}", null, cancellationToken).ConfigureAwait(false);
        return GetText(body, "status") switch
        {
            "COMPLETED" => ImportState.Completed,
            "FAILED" => ImportState.Failed,
            // Also without a status, which means that the hub does not know the token. That is never a success
            _ => ImportState.Running,
        };
    }

    private static HubProject Parse(JsonNode? node)
    {
        try
        {
            return new HubProject
            {
                Uuid = Guid.Parse(node!["uuid"]!.GetValue<string>()),
                Name = node["name"]!.GetValue<string>(),
                Version = node["version"]?.GetValue<string>(),
                IsContainer = node["classifier"]?.GetValue<string>() == "CONTAINER",
                // Not optional: a wrong guess would stop the checks of a build
                IsLatest = node["isLatest"]!.GetValue<bool>(),
                IsActive = node["active"]!.GetValue<bool>(),
                Tags = [.. (node["tags"] as JsonArray ?? []).Select(x => x!["name"]!.GetValue<string>())],
            };
        }
        catch (Exception ex) when (ex is NullReferenceException or InvalidOperationException or FormatException)
        {
            throw new HubException("A project has not the expected content. Is this Dependency-Track 5?", ex);
        }
    }

    private async Task<(JsonNode? Body, int Total)> SendAsync(HttpMethod method, string uri, HttpContent? content, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(method, uri) { Content = content };
            using var response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                return (null, 0);
            }

            if (!response.IsSuccessStatusCode)
            {
                var reason = GetReason(Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false)));
                throw new HubException($"Dependency-Track answered {(int)response.StatusCode} to {method} {uri}.{reason}", response.StatusCode);
            }

            var total = response.Headers.TryGetValues("X-Total-Count", out var values) ? int.Parse(values.First(), CultureInfo.InvariantCulture) : 0;
            var body = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            return (JsonNode.Parse(body, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }), total);
        }
        catch (JsonException ex)
        {
            throw new HubException($"The answer to {uri} is not JSON. Is this the address of Dependency-Track 5? {ex.Message}", ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or FormatException or TaskCanceledException { InnerException: TimeoutException })
        {
            throw new HubException($"Dependency-Track could not be used: {ex.Message}", ex);
        }
    }

    private static string? GetText(JsonNode? node, string name) => ((node as JsonObject)?[name] as JsonValue)?.TryGetValue<string>(out var text) == true ? text : null;

    /// <summary>Why a request was refused, as a short text on one line. A page of a proxy says nothing useful.</summary>
    private static string GetReason(string body)
    {
        var reason = body.Trim();
        if (reason.StartsWith('<'))
        {
            return "";
        }

        try
        {
            var problem = JsonNode.Parse(reason) as JsonObject;
            var errors = (problem?["errors"] as JsonArray ?? []).Select(x => x?.ToString());
            reason = string.Join(' ', errors.Prepend(GetText(problem, "detail")).Where(x => !string.IsNullOrWhiteSpace(x)));
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            // Dependency-Track often answers with plain text
        }

        reason = string.Concat(reason.Select(x => char.IsControl(x) ? ' ' : x));
        return reason.Length == 0 ? "" : $" {(reason.Length > MaximumReasonLength ? $"{reason[..MaximumReasonLength]}..." : reason)}";
    }
}
