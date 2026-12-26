using System.Net;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.DependencyTrackPlugin;

/// <summary>Offers the projects of Dependency-Track as builds.</summary>
internal sealed class InventoryService(DependencyTrackClient client, IHub hub, PluginList plugins) : Inventory.InventoryBase
{
    private const string Permission = "VIEW_PORTFOLIO";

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
            throw PluginWebHost.Explain(ex, Permission);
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
            components = [.. (await client.GetListAsync($"/v1/component/project/{id}", context.CancellationToken).ConfigureAwait(false)).Select(Collector.DependencyTrack.BuildComponent.Parse)];
        }
        catch (HubException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            throw CreateNotFound();
        }
        catch (HubException ex)
        {
            throw PluginWebHost.Explain(ex, Permission);
        }

        await responseStream.WriteAsync(new ComponentsPart { Validity = PluginWebHost.CreateValidity(_componentsValidity) }, context.CancellationToken).ConfigureAwait(false);
        foreach (var component in components)
        {
            await responseStream.WriteAsync(
                new ComponentsPart { Component = new Plugins.V1.BuildComponent { Component = Create(component.Name), IsIdentified = component.IsIdentified, IsFile = component.IsFile } },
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
            throw PluginWebHost.Explain(ex, Permission);
        }

        await responseStream.WriteAsync(new ComponentSearchPart { Total = total }, context.CancellationToken).ConfigureAwait(false);
        foreach (var (component, project) in items)
        {
            await responseStream.WriteAsync(new ComponentSearchPart { Component = new FoundComponent { BuildId = project.ToString(), Component = Create(component) } }, context.CancellationToken).ConfigureAwait(false);
        }
    }

    public static Component Create(ComponentName name) => new() { Name = name.Name, Version = name.Version, Purl = name.Purl ?? "" };

    private static Build Create(HubProject project, Bundle? bundle)
    {
        var build = new Build
        {
            Id = project.Uuid.ToString(),
            Kind = project.IsBundle ? BuildKind.Bundle : project.IsContainer ? BuildKind.Container : BuildKind.Application,
            Name = project.Name,
            Version = project.Version ?? "",
            IsNewest = project.IsLatest,
            IsActive = project.IsActive,
            SbomImportedAt = project.LastImport?.ToTimestamp(),
            CheckedAt = project.LastAnalysis?.ToTimestamp(),
            Environments = { GetTags(project, UsagePlanner.TagPrefix) },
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
