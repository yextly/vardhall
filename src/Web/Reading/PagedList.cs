using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Web.Reading;

/// <summary>Reads a long list, several pages at the same time. An incomplete list is an error, never a short result.</summary>
internal static class PagedList
{
    private const int PageSize = 100;
    private const int SimultaneousPages = 4;

    /// <param name="client">The hub.</param>
    /// <param name="path">The list, with at least one parameter.</param>
    /// <param name="getKey">What makes an item different from the others.</param>
    /// <param name="parse">Keeps what is needed, because the whole answers can be too large for the memory.</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    public static async Task<IReadOnlyList<T>> ReadAsync<T>(DependencyTrackClient client, string path, Func<JsonNode, string?> getKey, Func<JsonNode, T> parse, CancellationToken cancellationToken)
    {
        var items = new ConcurrentDictionary<string, T>(StringComparer.Ordinal);

        async Task<int> ReadPageAsync(int page, CancellationToken token)
        {
            var (body, total) = await client.SendAsync(HttpMethod.Get, string.Create(CultureInfo.InvariantCulture, $"{path}&pageNumber={page}&pageSize={PageSize}"), null, token).ConfigureAwait(false);
            foreach (var item in body as JsonArray ?? throw new HubException($"The answer to {path} is not a list."))
            {
                var key = item == null ? null : getKey(item);
                items[key ?? throw new HubException($"The answer to {path} has not the expected content. Is this Dependency-Track 5?")] = parse(item!);
            }

            return total;
        }

        var total = await ReadPageAsync(1, cancellationToken).ConfigureAwait(false);
        var options = new ParallelOptions { MaxDegreeOfParallelism = SimultaneousPages, CancellationToken = cancellationToken };
        await Parallel.ForEachAsync(Enumerable.Range(2, Math.Max(0, ((total + PageSize - 1) / PageSize) - 1)), options, async (page, token) => await ReadPageAsync(page, token).ConfigureAwait(false)).ConfigureAwait(false);

        return items.Count == total ? [.. items.Values] : throw new HubException($"Only {items.Count} of {total} items of {path} could be read. Try again.");
    }
}
