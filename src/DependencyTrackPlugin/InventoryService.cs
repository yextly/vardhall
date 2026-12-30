using System.Net;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Yextly.Vardhall.Collector;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Uploads;
using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.DependencyTrackPlugin;

/// <summary>Offers the projects of Dependency-Track as builds.</summary>
internal sealed class InventoryService(DependencyTrackClient client, IHub hub, PluginList plugins, ILogger<InventoryService> logger) : Inventory.InventoryBase
{
    private const string Permission = "VIEW_PORTFOLIO";
    private const string UploadPermissions = "VIEW_PORTFOLIO, BOM_UPLOAD and PROJECT_CREATION_UPLOAD";
    private const string MarkPermission = "PORTFOLIO_MANAGEMENT_UPDATE";

    // The content of an SBOM never changes. Whether a component is identified is decided at its import
    private static readonly TimeSpan _componentsValidity = TimeSpan.FromDays(30);

    public override async Task GetBuilds(BuildsRequest request, IServerStreamWriter<BuildsPart> responseStream, ServerCallContext context)
    {
        plugins.Require(request.PluginId, PluginKind.Inventory);

        IReadOnlyList<HubProject> projects;
        Dictionary<Guid, Bundle> bundles;
        try
        {
            projects = await hub.GetProjectsAsync(context.CancellationToken).ConfigureAwait(false);
            bundles = (await hub.GetBundlesAsync(projects, context.CancellationToken).ConfigureAwait(false)).ToDictionary(x => x.Project.Uuid);
        }
        catch (HubException ex)
        {
            throw PluginWebHost.Explain(ex, ex.Describe(Permission));
        }

        await responseStream.WriteAsync(new BuildsPart { Validity = PluginWebHost.CreateValidity(PluginWebHost.Validity) }, context.CancellationToken).ConfigureAwait(false);
        foreach (var project in projects)
        {
            await responseStream.WriteAsync(new BuildsPart { Build = Create(project, bundles.GetValueOrDefault(project.Uuid)) }, context.CancellationToken).ConfigureAwait(false);
        }
    }

    public override async Task GetComponents(ComponentsRequest request, IServerStreamWriter<ComponentsPart> responseStream, ServerCallContext context)
    {
        plugins.Require(request.PluginId, PluginKind.Inventory);
        if (!Guid.TryParse(request.BuildId, out var id))
        {
            throw CreateNotFound();
        }

        List<Collector.DependencyTrack.BuildComponent> components;
        try
        {
            components = [.. (await client.GetComponentsAsync(id, context.CancellationToken).ConfigureAwait(false)).Select(Collector.DependencyTrack.BuildComponent.Parse)];
        }
        catch (HubException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            throw CreateNotFound();
        }
        catch (HubException ex)
        {
            throw PluginWebHost.Explain(ex, ex.Describe(Permission));
        }

        await responseStream.WriteAsync(new ComponentsPart { Validity = PluginWebHost.CreateValidity(_componentsValidity) }, context.CancellationToken).ConfigureAwait(false);
        foreach (var component in components)
        {
            await responseStream.WriteAsync(
                new ComponentsPart { Component = new Plugins.V1.BuildComponent { Component = Create(component.Name), IsIdentified = component.IsIdentified, IsFile = component.IsFile, Cpe = component.Cpe ?? "", IsOperatingSystem = component.IsOperatingSystem } },
                context.CancellationToken).ConfigureAwait(false);
        }
    }

    public override async Task FindComponents(ComponentSearchRequest request, IServerStreamWriter<ComponentSearchPart> responseStream, ServerCallContext context)
    {
        plugins.Require(request.PluginId, PluginKind.Inventory);
        PluginList.RequireArgument(request.Text.Length > 0, "The text to search is missing.");
        PluginList.RequireArgument(request.Limit > 0, "The limit has to be at least 1.");

        IReadOnlyList<(ComponentName Component, Guid Project)> items;
        int total;
        try
        {
            (items, total) = await ComponentSearch.FindAsync(client, request.Text, request.Limit, context.CancellationToken).ConfigureAwait(false);
        }
        catch (HubException ex)
        {
            throw PluginWebHost.Explain(ex, ex.Describe(Permission));
        }

        await responseStream.WriteAsync(new ComponentSearchPart { Total = total }, context.CancellationToken).ConfigureAwait(false);
        foreach (var (component, project) in items)
        {
            await responseStream.WriteAsync(new ComponentSearchPart { Component = new FoundComponent { BuildId = project.ToString(), Component = Create(component) } }, context.CancellationToken).ConfigureAwait(false);
        }
    }

    public override async Task FindFiles(FileSearchRequest request, IServerStreamWriter<FileSearchPart> responseStream, ServerCallContext context)
    {
        plugins.Require(request.PluginId, PluginKind.Inventory);
        PluginList.RequireArgument(request.Purl.Length > 0, "The package URL is missing.");
        PluginList.RequireArgument(request.Limit > 0, "The limit has to be at least 1.");

        IReadOnlyList<(Guid Project, string Path)> items;
        int total;
        try
        {
            (items, total) = await ComponentSearch.FindFilesAsync(client, request.Purl, request.Limit, context.CancellationToken).ConfigureAwait(false);
        }
        catch (HubException ex)
        {
            throw PluginWebHost.Explain(ex, ex.Describe(Permission));
        }

        await responseStream.WriteAsync(new FileSearchPart { Total = total }, context.CancellationToken).ConfigureAwait(false);
        foreach (var (project, path) in items)
        {
            await responseStream.WriteAsync(new FileSearchPart { File = new ComponentFile { BuildId = project.ToString(), Path = path } }, context.CancellationToken).ConfigureAwait(false);
        }
    }

    public override async Task<UploadResult> Upload(IAsyncStreamReader<UploadPart> requestStream, ServerCallContext context)
    {
        var header = await requestStream.MoveNext(context.CancellationToken).ConfigureAwait(false) ? requestStream.Current.Header : null;
        PluginList.RequireArgument(header != null, "The name of the build has to come first.");
        plugins.Require(header!.PluginId, PluginKind.Inventory);

        using var content = new MemoryStream();
        while (await requestStream.MoveNext(context.CancellationToken).ConfigureAwait(false))
        {
            var part = requestStream.Current.Content;
            PluginList.RequireArgument(content.Length + part.Length <= SbomUpload.MaximumSize, SbomUpload.TooLarge);
            part.WriteTo(content);
        }

        SbomUpload upload;
        try
        {
            upload = SbomUpload.Create(content.ToArray(), header.Name, header.Version, header.IsNewest, header.VersionLine.Length == 0 ? null : header.VersionLine);
        }
        catch (CollectionException ex)
        {
            return new UploadResult { Refusal = ex.Message };
        }

        try
        {
            return new UploadResult { UploadId = (await hub.UploadAsync(upload, context.CancellationToken).ConfigureAwait(false)).ToString() };
        }
        // Dependency-Track says the same when the key is wrong and when it may not create a project
        catch (HubException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw PluginWebHost.Explain(ex, $"Dependency-Track refused the upload. The API key of this host is wrong, or it needs the permissions {UploadPermissions}.");
        }
        catch (HubException ex) when (!ex.CanPassByItself && (ex.StatusCode is not (null or HttpStatusCode.NotFound)))
        {
            Log.Refused(logger, DependencyTrackConnection.Redact(ex.Message));
            // The reason is about the SBOM, and only its sender can correct it
            return new UploadResult { Refusal = $"{ex.Describe(UploadPermissions)} {ex.Reason}".Trim() };
        }
        catch (HubException ex)
        {
            throw PluginWebHost.Explain(ex, ex.Describe(UploadPermissions));
        }
    }

    public override async Task<UploadStateResult> GetUpload(UploadStateRequest request, ServerCallContext context)
    {
        plugins.Require(request.PluginId, PluginKind.Inventory);
        if (!Guid.TryParse(request.UploadId, out var id))
        {
            return new UploadStateResult();
        }

        try
        {
            return new UploadStateResult
            {
                State = await hub.GetImportStateAsync(id, context.CancellationToken).ConfigureAwait(false) switch
                {
                    ImportState.Completed => UploadState.Imported,
                    ImportState.Failed => UploadState.Failed,
                    ImportState.Unknown => UploadState.Unspecified,
                    _ => UploadState.Running,
                },
            };
        }
        catch (HubException ex)
        {
            throw PluginWebHost.Explain(ex, ex.Describe("BOM_UPLOAD"));
        }
    }

    public override async Task<MarkBuildResult> MarkBuild(MarkBuildRequest request, ServerCallContext context)
    {
        plugins.Require(request.PluginId, PluginKind.Inventory);
        PluginList.RequireArgument(Guid.TryParse(request.BuildId, out var id), "The id of the build is not one of this plugin.");

        try
        {
            var tags = request.Environments.Select(x => EnvironmentTags.Prefix + x).ToHashSet(StringComparer.Ordinal);
            await hub.UpdateAsync(id, tags, EnvironmentTags.IsTag, request.IsActive, request.HasIsClosed ? request.IsClosed : null, context.CancellationToken).ConfigureAwait(false);
            return new MarkBuildResult();
        }
        catch (HubException ex) when (ex.ConcernsOneProject)
        {
            Log.Refused(logger, DependencyTrackConnection.Redact(ex.Message));
            return new MarkBuildResult { Refusal = $"{ex.Describe(MarkPermission)} {ex.Reason}".Trim() };
        }
        catch (HubException ex)
        {
            throw PluginWebHost.Explain(ex, ex.Describe(MarkPermission));
        }
    }

    public static Component Create(ComponentName name) => new() { Name = name.Name, Version = name.Version, Purl = name.Purl ?? "" };

    private static Build Create(HubProject project, Bundle? bundle)
    {
        var build = new Build
        {
            Id = project.Uuid.ToString(),
            Kind = project.IsEmpty ? BuildKind.Unspecified : project.Kind switch
            {
                ItemKind.Bundle => BuildKind.Bundle,
                ItemKind.Container => BuildKind.Container,
                ItemKind.Cluster => BuildKind.Cluster,
                ItemKind.Vm => BuildKind.Vm,
                _ => BuildKind.Application,
            },
            Name = project.Name,
            Version = project.Version ?? "",
            IsNewest = project.IsLatest,
            IsActive = project.IsActive,
            SbomImportedAt = project.LastImport?.ToTimestamp(),
            CheckedAt = project.LastAnalysis?.ToTimestamp(),
            Environments = { GetTags(project, EnvironmentTags.Prefix) },
            VersionLines = { GetTags(project, VersionLines.TagPrefix) },
            IsClosed = VersionLines.IsMarkedForPruning(project),
        };
        foreach (var (container, applications) in bundle?.Containers ?? new Dictionary<ContainerReference, IReadOnlySet<ApplicationReference>>())
        {
            build.Containers.Add(new BundledContainer
            {
                Name = container.Name,
                Version = container.Version,
                Applications = { applications.Select(x => new BundledApplication { Name = x.Name, Version = x.Version }) },
            });
        }

        return build;
    }

    private static IEnumerable<string> GetTags(HubProject project, string prefix) => project.Tags
        .Where(x => x.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        .Select(x => x[prefix.Length..].Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Order(StringComparer.OrdinalIgnoreCase);

    private static RpcException CreateNotFound() => new(new Status(StatusCode.NotFound, "There is no such build."));
}
