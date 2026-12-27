using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Yextly.Vardhall.Collector.DependencyTrack;

/// <summary>Reads a long list, several pages at the same time. An incomplete list is an error, never a short result.</summary>
internal static class PagedList
{
    private const int SimultaneousPages = 4;
    private const int MaximumAttempts = 3;

    /// <summary>One for each attempt. A list can change while it is read, and Dependency-Track 5.2.3 does not give every list a fixed order, so one item can be on two pages while another is
    /// on none. Other borders between the pages make the same gap unlikely.</summary>
    private static readonly int[] _pageSizes = [100, 97, 89];

    /// <summary>Reads the whole list again when an item is missing. Nothing of the earlier attempt is kept, because it can be old.</summary>
    /// <param name="path">For the message.</param>
    /// <param name="readAsync">Reads all the pages of the given size, and says how many items there should be.</param>
    /// <param name="attempts">How often at most.</param>
    public static async Task<IReadOnlyList<T>> ReadCompletelyAsync<T>(string path, Func<int, Task<(IReadOnlyList<T> Items, int Total)>> readAsync, int attempts = MaximumAttempts)
    {
        for (var attempt = 0; ; attempt++)
        {
            var (items, total) = await readAsync(_pageSizes[attempt]).ConfigureAwait(false);
            if (items.Count == total)
            {
                return items;
            }

            if (total == 0)
            {
                throw new HubException($"The answer to {path} does not say how many items there are. A proxy can have removed the header X-Total-Count.");
            }

            if (attempt == attempts - 1)
            {
                throw new HubException($"Only {items.Count} of {total} items of {path} could be read. Attempts: {attempts}.") { IsIncomplete = true };
            }
        }
    }

    /// <param name="client">The hub.</param>
    /// <param name="path">The list, with at least one parameter.</param>
    /// <param name="getKey">What makes an item different from the others.</param>
    /// <param name="parse">Keeps what is needed, because the whole answers can be too large for the memory.</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    /// <param name="attempts">How often at most.</param>
    public static Task<IReadOnlyList<T>> ReadAsync<T>(DependencyTrackClient client, string path, Func<JsonNode, string?> getKey, Func<JsonNode, T> parse, CancellationToken cancellationToken, int attempts = MaximumAttempts) =>
        ReadCompletelyAsync(path, x => ReadOnceAsync(client, path, x, getKey, parse, cancellationToken), attempts);

    private static async Task<(IReadOnlyList<T> Items, int Total)> ReadOnceAsync<T>(DependencyTrackClient client, string path, int pageSize, Func<JsonNode, string?> getKey, Func<JsonNode, T> parse, CancellationToken cancellationToken)
    {
        var items = new ConcurrentDictionary<string, T>(StringComparer.Ordinal);

        async Task<int> ReadPageAsync(int page, CancellationToken token)
        {
            var (body, total) = await client.SendAsync(HttpMethod.Get, string.Create(CultureInfo.InvariantCulture, $"{path}&pageNumber={page}&pageSize={pageSize}"), null, token).ConfigureAwait(false);
            foreach (var item in body as JsonArray ?? throw new HubException($"The answer to {path} is not a list."))
            {
                var key = item == null ? null : getKey(item);
                items[key ?? throw new HubException($"The answer to {path} has not the expected content. Is this Dependency-Track 5?")] = parse(item!);
            }

            return total;
        }

        var total = await ReadPageAsync(1, cancellationToken).ConfigureAwait(false);
        var options = new ParallelOptions { MaxDegreeOfParallelism = SimultaneousPages, CancellationToken = cancellationToken };
        await Parallel.ForEachAsync(Enumerable.Range(2, Math.Max(0, ((total + pageSize - 1) / pageSize) - 1)), options, async (page, token) => await ReadPageAsync(page, token).ConfigureAwait(false)).ConfigureAwait(false);

        return ([.. items.Values], total);
    }
}
