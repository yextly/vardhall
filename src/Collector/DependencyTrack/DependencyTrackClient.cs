using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.Connection;

namespace Yextly.Vardhall.Collector.DependencyTrack;

/// <summary>Sends requests to Dependency-Track 5, and turns every failure into a <see cref="HubException"/>.</summary>
internal sealed class DependencyTrackClient
{
    private const int MaximumReasonLength = 500;

    private readonly HttpClient _client;
    private readonly string _root;
    private readonly string _key;
    private readonly bool _isSession;

    /// <param name="client">Must not follow redirects, or the key could be sent to another server.</param>
    /// <param name="address">The address of Dependency-Track, without "/api".</param>
    /// <param name="key">An API key, or what the sign-in of a person answered.</param>
    /// <param name="isSession">The key is from a sign-in.</param>
    public DependencyTrackClient(HttpClient client, Uri address, string key, bool isSession = false)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(address);

        _client = client;
        _root = $"{address.AbsoluteUri.TrimEnd('/')}/api";
        _key = key;
        _isSession = isSession;
    }

    /// <summary>Reads all pages of a list. Each item has to have a "uuid".</summary>
    public Task<IReadOnlyList<JsonObject>> GetListAsync(string path, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);

        return PagedList.ReadCompletelyAsync(path, x => ReadOnceAsync(path, x, cancellationToken));
    }

    private async Task<(IReadOnlyList<JsonObject> Items, int Total)> ReadOnceAsync(string path, int pageSize, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        var separator = path.Contains('?', StringComparison.Ordinal) ? '&' : '?';

        for (var page = 1; ; page++)
        {
            var (body, total) = await SendAsync(HttpMethod.Get, $"{path}{separator}pageNumber={page}&pageSize={pageSize}", null, cancellationToken).ConfigureAwait(false);
            var items = body as JsonArray ?? throw new HubException($"The answer to {path} is not a list.");

            foreach (var item in items)
            {
                var uuid = GetText(item, "uuid") ?? throw new HubException($"The answer to {path} has not the expected content. Is this Dependency-Track 5?");
                result[uuid] = (JsonObject)item!;
            }

            // A server that ignores the page number would repeat the first page without end
            if ((items.Count == pageSize) && (result.Count < total) && (page * pageSize < total))
            {
                continue;
            }

            // An item that moved to another page while reading is missing here, and must not be treated as not in the hub
            return ([.. result.Values], total);
        }
    }

    /// <summary>Reads the components of one project.</summary>
    public Task<IReadOnlyList<JsonObject>> GetComponentsAsync(Guid project, CancellationToken cancellationToken) =>
        // Without a name to sort by, Dependency-Track 5.2.3 does not also sort by the id, and two components with the same name and version can change places between two pages
        GetListAsync($"/v1/component/project/{project}?sortName=name&sortOrder=asc", cancellationToken);

    public async Task<JsonNode?> SendJsonAsync(HttpMethod method, string path, JsonObject content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);

        using var body = new StringContent(content.ToJsonString(), Encoding.UTF8, "application/json");
        return (await SendAsync(method, path, body, cancellationToken).ConfigureAwait(false)).Body;
    }

    /// <param name="method">The kind of request.</param>
    /// <param name="path">What follows "/api", such as "/v1/project".</param>
    /// <param name="content">The body. Null for none.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The body of the answer, and how many items there are when it is one page of a list.</returns>
    public async Task<(JsonNode? Body, int Total)> SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken cancellationToken)
    {
        var uri = $"{_root}{path}";
        try
        {
            using var request = new HttpRequestMessage(method, uri) { Content = content };
            if (_isSession)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);
            }
            else
            {
                request.Headers.Add("X-Api-Key", _key);
            }

            using var response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.NotModified or HttpStatusCode.NoContent or HttpStatusCode.Accepted)
            {
                return (null, 0);
            }

            if (!response.IsSuccessStatusCode)
            {
                var reason = GetReason(Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false)));
                throw new HubException($"Dependency-Track answered {(int)response.StatusCode} to {method} {uri}.{reason}", response.StatusCode, Hide(reason));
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
            throw new HubException($"Dependency-Track could not be used: {ConnectionSettings.GetMessage(ex)}", ex);
        }
    }

    private string Hide(string reason) => reason.Trim().Replace(_key, "(key)", StringComparison.Ordinal).Replace(new Uri(_root).Authority, "(address)", StringComparison.OrdinalIgnoreCase);

    public static string? GetText(JsonNode? node, string name) => ((node as JsonObject)?[name] as JsonValue)?.TryGetValue<string>(out var text) == true ? text : null;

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
            if (JsonNode.Parse(reason) is not JsonObject problem)
            {
                return "";
            }

            var errors = (problem["errors"] as JsonArray ?? []).Select(x => x?.ToString());
            var known = string.Join(' ', errors.Prepend(GetText(problem, "detail")).Where(x => !string.IsNullOrWhiteSpace(x)));
            // Some answers have a form of their own, such as the one to a wrong policy expression
            reason = known.Length > 0 ? known : reason;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            // Dependency-Track often answers with plain text
        }

        reason = string.Concat(reason.Select(x => char.IsControl(x) ? ' ' : x));
        return reason.Length == 0 ? "" : $" {(reason.Length > MaximumReasonLength ? $"{reason[..MaximumReasonLength]}..." : reason)}";
    }
}
