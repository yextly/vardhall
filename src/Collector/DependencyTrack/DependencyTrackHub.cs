using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.Clusters;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Uploads;

namespace Yextly.Vardhall.Collector.DependencyTrack;

/// <summary>Reads and changes the projects of Dependency-Track 5 through its REST interface.</summary>
internal sealed class DependencyTrackHub : IHub
{
    // The answer of a proxy, or of a wrong address, is a 404 too
    private const string ProjectNotFound = "The project could not be found.";

    private readonly DependencyTrackClient _client;

    /// <param name="client">Marking builds needs the permissions VIEW_PORTFOLIO and PORTFOLIO_MANAGEMENT_UPDATE, uploading needs BOM_UPLOAD and PROJECT_CREATION_UPLOAD, and with a version line VIEW_PORTFOLIO too.</param>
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

    public async Task<IReadOnlyList<Bundle>> GetBundlesAsync(IReadOnlyList<HubProject> projects, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(projects);

        var result = new List<Bundle>();
        foreach (var project in projects.Where(x => x.IsBundle))
        {
            var components = await _client.GetComponentsAsync(project.Uuid, cancellationToken).ConfigureAwait(false);
            result.Add(ParseBundle(project, components));
        }

        return result;
    }

    public async Task UpdateAsync(Guid project, IReadOnlySet<string> tags, Func<string, bool> ownsTag, bool isActive, bool? isRetired, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tags);
        ArgumentNullException.ThrowIfNull(ownsTag);

        // Read again, because a tag or a newer build can have been added since the list was read. Vardhall
        // passes on no upload meanwhile. One that goes to Dependency-Track directly is still possible in the moment between this and the change
        var (body, _) = await _client.SendAsync(HttpMethod.Get, $"/v1/project/{project}", null, cancellationToken).ConfigureAwait(false);
        var current = Parse(body);

        // An earlier version of the hub does not say it
        var hasPruneTag = isRetired ?? VersionLines.IsMarkedForPruning(current);
        // Dependency-Track replaces the whole list of tags. It also resets isLatest and active when they are left out
        var change = new JsonObject
        {
            ["isLatest"] = current.IsLatest,
            // An old device can still be marked as the latest beside the new entry of its VM
            ["active"] = isActive || (current.IsLatest && !current.IsVm && !hasPruneTag),
            ["tags"] = new JsonArray([.. current.Tags.Where(x => !ownsTag(x) && !VersionLines.IsPruneTag(x)).Concat(tags).Concat(hasPruneTag ? [VersionLines.PruneTag] : Enumerable.Empty<string>()).Select(x => (JsonNode)new JsonObject { ["name"] = x })]),
        };
        await _client.SendJsonAsync(HttpMethod.Patch, $"/v1/project/{project}", change, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Guid> UploadAsync(SbomUpload upload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(upload);

        using var form = new MultipartFormDataContent
        {
            { new StringContent("true"), "autoCreate" },
            { new StringContent(upload.Name), "projectName" },
            { new StringContent(upload.Type == SbomUpload.Vm ? SbomUpload.VmVersion : upload.Version), "projectVersion" },
            { new StringContent(upload.IsLatest ? "true" : "false"), "isLatest" },
        };
        if ((upload.Line != null) && !await ExistsAsync(upload, cancellationToken).ConfigureAwait(false))
        {
            // Only a new entry gets the tag. With a key that may change projects, it would replace the tags that say where the build is in use
            form.Add(new StringContent(VersionLines.TagPrefix + upload.Line), "projectTags");
        }

        // A proxy in front of the hub often limits the size of a request
        var file = new ByteArrayContent(upload.Compress());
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
            // It stores the import before it answers the upload, so this is never a new one. It forgets each some time after its end
            null => ImportState.Unknown,
            _ => ImportState.Running,
        };
    }

    private async Task<bool> ExistsAsync(SbomUpload upload, CancellationToken cancellationToken)
    {
        try
        {
            await _client.SendAsync(HttpMethod.Get, $"/v1/project/lookup?name={Uri.EscapeDataString(upload.Name)}&version={Uri.EscapeDataString(upload.Version)}", null, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (HubException ex) when ((ex.StatusCode == HttpStatusCode.NotFound) && ex.Message.Contains(ProjectNotFound, StringComparison.Ordinal))
        {
            return false;
        }
    }

    private static Bundle ParseBundle(HubProject project, IReadOnlyList<JsonObject> components)
    {
        try
        {
            var byId = components.ToDictionary(x => Guid.Parse(x["uuid"]!.GetValue<string>()));
            var containers = new Dictionary<ContainerReference, IReadOnlySet<ApplicationReference>>();

            foreach (var component in components.Where(x => DependencyTrackClient.GetText(x, "classifier") == "CONTAINER"))
            {
                // A list written as text. Missing when there is none
                var dependencies = DependencyTrackClient.GetText(component, "directDependencies") is { Length: > 0 } text ? JsonNode.Parse(text)!.AsArray() : [];
                var applications = dependencies
                    .Select(x => byId.TryGetValue(Guid.Parse(x!["uuid"]!.GetValue<string>()), out var found) ? found : throw new HubException($"The bundle {project} changed while it was read. Try again."))
                    .Where(x => DependencyTrackClient.GetText(x, "classifier") == "APPLICATION")
                    .Select(x => new ApplicationReference { Name = x["name"]!.GetValue<string>(), Version = DependencyTrackClient.GetText(x, "version") ?? "" });
                var reference = new ContainerReference { Name = component["name"]!.GetValue<string>(), Version = DependencyTrackClient.GetText(component, "version") ?? "" };

                // The same container can be there twice, for example with two digests
                containers[reference] = applications.Concat(containers.GetValueOrDefault(reference) ?? new HashSet<ApplicationReference>()).ToHashSet();
            }

            return new Bundle { Project = project, Containers = containers };
        }
        catch (Exception ex) when (ex is NullReferenceException or InvalidOperationException or FormatException or ArgumentException or JsonException)
        {
            throw new HubException($"The bundle {project} has not the expected content. Is this Dependency-Track 5?", ex);
        }
    }

    private static HubProject Parse(JsonNode? node)
    {
        try
        {
            // Both have the same type, and Dependency-Track keeps the package URL of what an SBOM describes
            var isPlatform = node!["classifier"]?.GetValue<string>() == "PLATFORM";
            var isCluster = isPlatform && (node["purl"]?.GetValue<string>().StartsWith(PublishedClusterPart.ClusterType, StringComparison.OrdinalIgnoreCase) == true);

            var version = node["version"]?.GetValue<string>();
            var isEmpty = (node["classifier"] == null) && (node["lastBomImport"] == null);
            var isVm = (node["classifier"]?.GetValue<string>() == "DEVICE") || (isEmpty && (version == SbomUpload.VmVersion));

            return new HubProject
            {
                Uuid = Guid.Parse(node["uuid"]!.GetValue<string>()),
                Name = node["name"]!.GetValue<string>(),
                Version = isVm && (version == SbomUpload.VmVersion) ? null : version,
                IsContainer = node["classifier"]?.GetValue<string>() == "CONTAINER",
                IsBundle = isPlatform && !isCluster,
                IsCluster = isCluster,
                IsVm = isVm,
                IsEmpty = isEmpty && !isVm,
                // Not optional: a wrong guess would stop the checks of a build
                IsLatest = node["isLatest"]!.GetValue<bool>(),
                IsActive = node["active"]!.GetValue<bool>(),
                LastImport = node["lastBomImport"] is { } import ? DateTimeOffset.FromUnixTimeMilliseconds(import.GetValue<long>()) : null,
                LastAnalysis = node["lastVulnerabilityAnalysis"] is { } analysis ? DateTimeOffset.FromUnixTimeMilliseconds(analysis.GetValue<long>()) : null,
                Tags = [.. (node["tags"] as JsonArray ?? []).Select(x => x!["name"]!.GetValue<string>())],
            };
        }
        catch (Exception ex) when (ex is NullReferenceException or InvalidOperationException or FormatException or ArgumentOutOfRangeException)
        {
            throw new HubException("A project has not the expected content. Is this Dependency-Track 5?", ex);
        }
    }
}
