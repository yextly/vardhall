using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Uploads;

namespace Yextly.Vardhall.Collector.Hub;

/// <summary>Reads and changes the projects of Dependency-Track 5 through its REST interface.</summary>
internal sealed class DependencyTrackHub : IHub
{
    private readonly DependencyTrackClient _client;

    /// <param name="client">Marking builds needs the permissions VIEW_PORTFOLIO and PORTFOLIO_MANAGEMENT_UPDATE, uploading needs BOM_UPLOAD and PROJECT_CREATION_UPLOAD.</param>
    public DependencyTrackHub(DependencyTrackClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    public async Task<IReadOnlyList<HubProject>> GetProjectsAsync(CancellationToken cancellationToken)
    {
        var items = await _client.GetListAsync("/v1/project?excludeInactive=false", cancellationToken).ConfigureAwait(false);
        return [.. items.Select(Parse)];
    }

    public async Task UpdateAsync(Guid project, IReadOnlySet<string> tags, Func<string, bool> ownsTag, bool isActive, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tags);
        ArgumentNullException.ThrowIfNull(ownsTag);

        // Read again, because a tag or a newer build can have been added since the list was read. An upload in the moment between
        // this and the change is still possible, so uploads and this command must not run at the same time
        var (body, _) = await _client.SendAsync(HttpMethod.Get, $"/v1/project/{project}", null, cancellationToken).ConfigureAwait(false);
        var current = Parse(body);

        // Dependency-Track replaces the whole list of tags. It also resets isLatest and active when they are left out
        var change = new JsonObject
        {
            ["isLatest"] = current.IsLatest,
            ["active"] = isActive || (current.IsLatest && !VersionLines.IsMarkedForPruning(current)),
            ["tags"] = new JsonArray([.. current.Tags.Where(x => !ownsTag(x)).Concat(tags).Select(x => (JsonNode)new JsonObject { ["name"] = x })]),
        };
        await _client.SendJsonAsync(HttpMethod.Patch, $"/v1/project/{project}", change, cancellationToken).ConfigureAwait(false);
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

        using var form = new MultipartFormDataContent
        {
            { new StringContent("true"), "autoCreate" },
            { new StringContent(upload.Name), "projectName" },
            { new StringContent(upload.Version), "projectVersion" },
            { new StringContent(upload.IsLatest ? "true" : "false"), "isLatest" },
        };
        if (upload.Line != null)
        {
            // Only a new entry gets the tag, as long as the key may not change projects. Otherwise it would replace the tags that say
            // where the build is in use
            form.Add(new StringContent(VersionLines.TagPrefix + upload.Line), "projectTags");
        }

        var file = new ByteArrayContent(compressed.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("application/gzip");
        form.Add(file, "bom", "sbom.json.gz");

        var (body, _) = await _client.SendAsync(HttpMethod.Post, "/v1/bom", form, cancellationToken).ConfigureAwait(false);
        return Guid.TryParse(DependencyTrackClient.GetText(body, "token"), out var token) ? token : throw new HubException("The answer to the upload has no token. Is this Dependency-Track 5?");
    }

    public async Task<ImportState> GetImportStateAsync(Guid token, CancellationToken cancellationToken)
    {
        var (body, _) = await _client.SendAsync(HttpMethod.Get, $"/v1/bom/token/{token}", null, cancellationToken).ConfigureAwait(false);
        return DependencyTrackClient.GetText(body, "status") switch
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
                LastImport = node["lastBomImport"] is { } import ? DateTimeOffset.FromUnixTimeMilliseconds(import.GetValue<long>()) : null,
                Tags = [.. (node["tags"] as JsonArray ?? []).Select(x => x!["name"]!.GetValue<string>())],
            };
        }
        catch (Exception ex) when (ex is NullReferenceException or InvalidOperationException or FormatException or ArgumentOutOfRangeException)
        {
            throw new HubException("A project has not the expected content. Is this Dependency-Track 5?", ex);
        }
    }
}
