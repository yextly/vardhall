using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace Yextly.Vardhall.Collector.DependencyTrack;

/// <summary>Finds a component in all the active builds.</summary>
internal static class ComponentSearch
{
    private const int SimultaneousReads = 4;

    // The search for a package URL finds longer versions too, and two programs in one build can have the same library
    private const int ResultsForEachBuild = 10;

    /// <param name="client">The key needs the permission VIEW_PORTFOLIO.</param>
    /// <param name="text">A part of a name, a name with its group, or the start of a package URL.</param>
    /// <param name="limit">With more than this, only the number of results is returned.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    public static async Task<(IReadOnlyList<(ComponentName Component, Guid Project)> Items, int Total)> FindAsync(DependencyTrackClient client, string text, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(text);

        // The name of an npm package can have a scope, which Dependency-Track stores apart
        var parts = text.StartsWith('@') ? text.Split('/', 2) : [text];
        var filter = text.StartsWith("pkg:", StringComparison.OrdinalIgnoreCase) ? $"purl={Uri.EscapeDataString(text)}"
            : parts.Length == 2 ? $"group={Uri.EscapeDataString(parts[0])}&name={Uri.EscapeDataString(parts[1])}"
            : $"name={Uri.EscapeDataString(text)}";
        var (items, total) = await SearchAsync(client, filter, limit, cancellationToken).ConfigureAwait(false);
        return ([.. items.Select(x => (x.Component, x.Project))], total);
    }

    /// <summary>Finds the files that contain a component, such as a program with a library inside.</summary>
    /// <param name="client">The key needs the permission VIEW_PORTFOLIO.</param>
    /// <param name="purl">Without qualifiers, and with the version.</param>
    /// <param name="limit">With more builds than this, no files are returned.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    /// <returns>With the number of builds. It is only known to be higher than the limit when there are far too many results.</returns>
    public static async Task<(IReadOnlyList<(Guid Project, string Path)> Items, int Total)> FindFilesAsync(DependencyTrackClient client, string purl, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(purl);

        var (items, total) = await SearchAsync(client, $"purl={Uri.EscapeDataString(purl)}", limit * ResultsForEachBuild, cancellationToken).ConfigureAwait(false);
        if (total > limit * ResultsForEachBuild)
        {
            return ([], total);
        }

        List<(string Id, ComponentName Component, Guid Project)> exact = [.. items.Where(x => x.Component.Purl == purl)];
        var builds = exact.DistinctBy(x => x.Project).Count();
        if (builds > limit)
        {
            return ([], builds);
        }

        var files = new ConcurrentBag<(Guid Project, string Path)>();
        var options = new ParallelOptions { MaxDegreeOfParallelism = SimultaneousReads, CancellationToken = cancellationToken };

        await Parallel.ForEachAsync(exact, options, async (item, token) =>
        {
            var (body, _) = await client.SendAsync(HttpMethod.Get, $"/v1/component/{item.Id}/property", null, token).ConfigureAwait(false);
            foreach (var property in body as JsonArray ?? [])
            {
                if (IsPath(property) && DependencyTrackClient.GetText(property, "propertyValue") is { Length: > 0 } path)
                {
                    files.Add((item.Project, path));
                }
            }
        }).ConfigureAwait(false);

        return ([.. files.Distinct()], builds);
    }

    private static async Task<(IReadOnlyList<(string Id, ComponentName Component, Guid Project)> Items, int Total)> SearchAsync(DependencyTrackClient client, string filter, int limit, CancellationToken cancellationToken)
    {
        var path = $"/v1/component/identity?excludeInactiveProjects=true&{filter}";

        var (_, total) = await client.SendAsync(HttpMethod.Get, $"{path}&pageNumber=1&pageSize=1", null, cancellationToken).ConfigureAwait(false);
        if (total > limit)
        {
            return ([], total);
        }

        var items = await PagedList.ReadAsync(
            client,
            path,
            x => DependencyTrackClient.GetText(x, "uuid"),
            x => (DependencyTrackClient.GetText(x, "uuid")!, ComponentName.Parse(x), Guid.TryParse(DependencyTrackClient.GetText(x["project"], "uuid"), out var id) ? id : throw new HubException("A component has no build. Is this Dependency-Track 5?")),
            cancellationToken).ConfigureAwait(false);

        // It can have grown since it was counted
        return (items.Count > limit ? [] : items, items.Count);
    }

    // As Syft writes it, and as "vardhall collect" does
    private static bool IsPath(JsonNode? property) => (DependencyTrackClient.GetText(property, "groupName"), DependencyTrackClient.GetText(property, "propertyName")) switch
    {
        ("syft", { } name) => name.StartsWith("location:", StringComparison.Ordinal) && name.EndsWith(":path", StringComparison.Ordinal),
        ("vardhall", "file:path") => true,
        _ => false,
    };
}
