using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Uploads;

namespace Yextly.Vardhall.Collector.Connection;

/// <summary>Sends requests to the hub, and turns every failure into a <see cref="HubException"/>.</summary>
internal sealed class VardhallClient
{
    private const int MaximumReasonLength = 1000;

    // In seconds. The hub answers earlier when the import ends
    private const int ImportWait = 10;

    private static readonly TimeSpan _maximumUpload = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan _maximumSearch = TimeSpan.FromMinutes(5);

    private readonly HttpClient _client;
    private readonly string _root;
    private readonly string _key;

    /// <param name="client">Must not follow redirects, or the key could be sent to another server.</param>
    /// <param name="address">The address of the hub, without "/api".</param>
    /// <param name="key">A key from the page "Keys".</param>
    public VardhallClient(HttpClient client, Uri address, string key)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(address);

        _client = client;
        _root = $"{address.AbsoluteUri.TrimEnd('/')}/api";
        _key = key;
    }

    /// <summary>Sends an SBOM. The import goes on after the answer.</summary>
    /// <returns>With the id to ask for the state of the import.</returns>
    public async Task<UploadReceipt> UploadAsync(SbomUpload upload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(upload);

        // Compressed, because a proxy in front of the hub often limits the size of a request
        using var content = new ByteArrayContent(upload.Compress());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        content.Headers.ContentEncoding.Add("gzip");

        var line = upload.Line == null ? "" : $"&line={Uri.EscapeDataString(upload.Line)}";
        // Only a container says it this way. A bundle has it in its file
        var applications = upload.Type == SbomUpload.Container
            ? string.Concat(upload.Contents.SelectMany(x => x.Applications).Select(x => $"&contains={Uri.EscapeDataString(ItemPath.Create(ItemKind.Application, x.Name, x.Version).ToString())}"))
            : "";
        var version = upload.Type == SbomUpload.Vm ? "" : $"&version={Uri.EscapeDataString(upload.Version)}";
        var path = $"/v1/uploads?name={Uri.EscapeDataString(upload.Name)}{version}&latest={(upload.IsLatest ? "true" : "false")}{line}{applications}";
        return await SendAsync(HttpMethod.Post, path, content, VardhallJsonContext.Default.UploadReceipt, _maximumUpload, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ImportState> GetImportStateAsync(Guid id, CancellationToken cancellationToken) =>
        (await SendAsync(HttpMethod.Get, $"/v1/uploads/{id}?wait={ImportWait}", null, VardhallJsonContext.Default.UploadProgress, _maximumSearch, cancellationToken).ConfigureAwait(false)).State;

    /// <param name="request">What runs somewhere, or does not any more.</param>
    /// <param name="isLinking">False when it does not any more.</param>
    /// <param name="cancellationToken">Stops it.</param>
    public async Task<LinkResult> LinkAsync(LinkRequest request, bool isLinking, CancellationToken cancellationToken)
    {
        using var content = JsonContent.Create(request, VardhallJsonContext.Default.LinkRequest);
        return await SendAsync(HttpMethod.Post, isLinking ? "/v1/links" : "/v1/links/remove", content, VardhallJsonContext.Default.LinkResult, _maximumSearch, cancellationToken).ConfigureAwait(false);
    }

    public async Task<RenewResult> RenewAsync(RenewRequest request, CancellationToken cancellationToken)
    {
        using var content = JsonContent.Create(request, VardhallJsonContext.Default.RenewRequest);
        return await SendAsync(HttpMethod.Post, "/v1/renewals", content, VardhallJsonContext.Default.RenewResult, _maximumSearch, cancellationToken).ConfigureAwait(false);
    }

    public async Task<RetireResult> RetireAsync(RetireRequest request, CancellationToken cancellationToken)
    {
        using var content = JsonContent.Create(request, VardhallJsonContext.Default.RetireRequest);
        return await SendAsync(HttpMethod.Post, "/v1/retirements", content, VardhallJsonContext.Default.RetireResult, _maximumSearch, cancellationToken).ConfigureAwait(false);
    }

    public Task<AffectedResult> FindAffectedAsync(string number, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Get, $"/v1/affected?number={Uri.EscapeDataString(number)}", null, VardhallJsonContext.Default.AffectedResult, _maximumSearch, cancellationToken);

    /// <param name="path">One item, or a folder.</param>
    /// <param name="holders">What leads to it, instead of what is inside.</param>
    /// <param name="cancellationToken">Stops it.</param>
    public Task<ItemList> ListAsync(ItemPath path, bool holders, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        return SendAsync(HttpMethod.Get, $"/v1/items?path={Uri.EscapeDataString(path.ToString())}{(holders ? "&holders=true" : "")}", null, VardhallJsonContext.Default.ItemList, _maximumSearch, cancellationToken);
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, HttpContent? content, JsonTypeInfo<T> type, TimeSpan maximum, CancellationToken cancellationToken)
        where T : class
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(maximum);
        try
        {
            using var request = new HttpRequestMessage(method, $"{_root}{path}") { Content = content };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);
            using var response = await _client.SendAsync(request, limit.Token).ConfigureAwait(false);
            var body = await response.Content.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false);

            return !response.IsSuccessStatusCode ? throw new HubException(Explain(response.StatusCode, body), response.StatusCode, GetReason(body) ?? "")
                : JsonSerializer.Deserialize(body, type) ?? throw new JsonException("It is empty.");
        }
        catch (JsonException ex)
        {
            throw new HubException($"The answer of {_root} could not be used. Is this the address of Vardhall, in the same version as this command? {ex.Message}", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new HubException($"Vardhall could not be used: {ConnectionSettings.GetMessage(ex)}", ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new HubException("Vardhall does not answer.", ex);
        }
    }

    // The words of the hub are for people, but they say nothing about a key. Without a reason, something else answered, such as a proxy
    private static string Explain(HttpStatusCode status, byte[] body) => (status, GetReason(body)) switch
    {
        (HttpStatusCode.Unauthorized, _) => $"Vardhall does not accept the key in {VardhallConnection.KeyVariable}. It is wrong, revoked or too old.",
        (HttpStatusCode.Forbidden, not null) => $"The key in {VardhallConnection.KeyVariable} is not for this. The page \"Keys\" says what it is for.",
        (_, { } reason) => reason,
        _ => $"Vardhall answered {(int)status} without a reason. Is this its address?",
    };

    private static string? GetReason(byte[] body)
    {
        try
        {
            var reason = DependencyTrackClient.GetText(JsonNode.Parse(body), "reason");
            return string.IsNullOrWhiteSpace(reason) ? null : string.Concat(reason.Take(MaximumReasonLength).Select(x => char.IsControl(x) ? ' ' : x));
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            // A page of a proxy says nothing useful
            return null;
        }
    }
}
