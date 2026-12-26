namespace Yextly.Vardhall.Collector.DependencyTrack;

/// <summary>Finds a component in all the active builds.</summary>
internal static class ComponentSearch
{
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
            x => (ComponentName.Parse(x), Guid.TryParse(DependencyTrackClient.GetText(x["project"], "uuid"), out var id) ? id : throw new HubException("A component has no build. Is this Dependency-Track 5?")),
            cancellationToken).ConfigureAwait(false);

        // It can have grown since it was counted
        return (items.Count > limit ? [] : items, items.Count);
    }
}
