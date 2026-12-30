using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Web.Client.SignIn;

/// <summary>Who uses the pages, and what only this person may ask the host.</summary>
public sealed class SessionState(HttpClient client)
{
    // The same name as in the host, which refuses a change without it
    private const string RequestHeader = "X-Vardhall-Request";

    /// <summary>Null while nobody is signed in.</summary>
    public SessionInfo? Session { get; private set; }

    /// <summary>False until the host said who this is.</summary>
    public bool IsKnown { get; private set; }

    /// <summary>The person has to choose a password and an authenticator app first.</summary>
    public bool NeedsSetUp { get; private set; }

    /// <summary>Why the host did not say who this is.</summary>
    public string? Failure { get; private set; }

    public event Action? Changed;

    /// <param name="permission">One of <see cref="Permissions"/>.</param>
    /// <returns>Only for what the pages show. The host checks every request itself.</returns>
    public bool May(string permission) => Session?.Permissions.Contains(permission) == true;

    public async Task LoadAsync()
    {
        var (session, failure, status) = await SendAsync<SessionInfo>(HttpMethod.Get, "session").ConfigureAwait(true);
        Session = session;
        // The host knows a person who is still at the set-up, but does not let them see anything
        NeedsSetUp = status == HttpStatusCode.Forbidden;
        Failure = (session != null) || (status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized) ? null : failure;
        IsKnown = true;
        Changed?.Invoke();
    }

    /// <summary>The host does not know the person any more, for example after eight hours.</summary>
    public void Forget()
    {
        if (Session != null)
        {
            Session = null;
            Changed?.Invoke();
        }
    }

    public async Task SignOutAsync()
    {
        await SendAsync<SessionInfo>(HttpMethod.Delete, "session").ConfigureAwait(true);
        await LoadAsync().ConfigureAwait(true);
    }

    /// <returns>The answer, or why there is none. Both are null when the host did it and has nothing to say.</returns>
    public async Task<(T? Answer, string? Failure)> AskAsync<T>(HttpMethod method, string address, object? body = null)
        where T : class
    {
        var (answer, failure, status) = await SendAsync<T>(method, address, body).ConfigureAwait(true);
        if (status == HttpStatusCode.Unauthorized)
        {
            Forget();
        }

        return (answer, failure);
    }

    private async Task<(T? Answer, string? Failure, HttpStatusCode? Status)> SendAsync<T>(HttpMethod method, string address, object? body = null)
        where T : class
    {
        try
        {
            using var request = new HttpRequestMessage(method, new Uri($"api/{address}", UriKind.Relative));
            request.Headers.Add(RequestHeader, "1");
            if (body != null)
            {
                request.Content = body as HttpContent ?? JsonContent.Create(body, ApiJsonContext.Default.GetTypeInfo(body.GetType())!);
            }

            using var response = await client.SendAsync(request).ConfigureAwait(true);
            if (!response.IsSuccessStatusCode)
            {
                var failure = await response.Content.ReadFromJsonAsync(ApiJsonContext.Default.Failure).ConfigureAwait(true);
                return (null, failure?.Reason ?? "The host answered with an error.", response.StatusCode);
            }

            return response.StatusCode == HttpStatusCode.NoContent
                ? (null, null, response.StatusCode)
                : (await response.Content.ReadFromJsonAsync((JsonTypeInfo<T>)ApiJsonContext.Default.GetTypeInfo(typeof(T))!).ConfigureAwait(true), null, response.StatusCode);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return (null, "The host sent an answer that this page does not understand. Load the page again.", null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (null, "The host of these pages cannot be reached.", null);
        }
    }
}
