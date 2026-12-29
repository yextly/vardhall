using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Web.Client;

/// <summary>Asks the host. Every failure becomes a text for the reader.</summary>
/// <param name="client">Has the address of the host.</param>
/// <param name="signedOut">Called when the host does not know the person any more.</param>
public sealed class HubApi(HttpClient client, Action? signedOut = null)
{
    /// <summary>When the hub was read for what is on the page. Null when nothing is.</summary>
    public DateTimeOffset? ReadAt { get; private set; }

    public event Action? ReadAtChanged;

    /// <returns>The answer, or why there is none.</returns>
    public async Task<(Answer<T>? Answer, Failure? Failure)> GetAsync<T>(string address, CancellationToken cancellationToken)
    {
        var (answer, failure) = await ReadAsync<T>(address, cancellationToken).ConfigureAwait(true);
        cancellationToken.ThrowIfCancellationRequested();

        ReadAt = answer?.ReadAt;
        ReadAtChanged?.Invoke();
        return (answer, failure);
    }

    /// <summary>The same for a part of a page. The rest of it is as old as before, so the time of the page stays.</summary>
    public async Task<(Answer<T>? Answer, Failure? Failure)> GetPartAsync<T>(string address, CancellationToken cancellationToken)
    {
        var result = await ReadAsync<T>(address, cancellationToken).ConfigureAwait(true);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    private async Task<(Answer<T>? Answer, Failure? Failure)> ReadAsync<T>(string address, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await client.GetAsync(new Uri($"api/{address}", UriKind.Relative), cancellationToken).ConfigureAwait(true);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                signedOut?.Invoke();
            }

            if (!response.IsSuccessStatusCode)
            {
                var failure = await response.Content.ReadFromJsonAsync(ApiJsonContext.Default.Failure, cancellationToken).ConfigureAwait(true);
                return (null, failure?.Reason == null ? new Failure("The host answered with an error.") : failure);
            }

            var type = (JsonTypeInfo<Answer<T>>)ApiJsonContext.Default.GetTypeInfo(typeof(Answer<T>))!;
            var answer = await response.Content.ReadFromJsonAsync(type, cancellationToken).ConfigureAwait(true);
            return answer == null ? (null, new Failure("The host sent an empty answer.")) : (answer, null);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return (null, new Failure("The host sent an answer that this page does not understand. Load the page again."));
        }
        catch (Exception ex) when ((ex is HttpRequestException) || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return (null, new Failure("The host of these pages cannot be reached."));
        }
    }
}
