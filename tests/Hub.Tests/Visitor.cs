using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>A browser of one person. It keeps the cookie by itself, because the client of .NET sends a secure one only over HTTPS.</summary>
internal sealed class Visitor(HttpClient client, TimeProvider? clock = null)
{
    private static readonly JsonSerializerOptions _options = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public string? Cookie { get; set; }

    public string? Key { get; set; }

    /// <summary>The computer of the visitor, as a proxy tells it to the host. Without one it is this computer.</summary>
    public string? Address { get; set; }

    public bool SendsHeader { get; set; } = true;

    public string? SetCookie { get; private set; }

    public async Task<(HttpStatusCode Status, string Body)> SendAsync(string method, string address, object? body = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(address, UriKind.Relative));
        if (Cookie != null)
        {
            request.Headers.Add("Cookie", $"{SessionService.CookieName}={Cookie}");
        }

        if (Key != null)
        {
            request.Headers.Add("Authorization", $"Bearer {Key}");
        }

        if (Address != null)
        {
            request.Headers.Add("X-Forwarded-For", Address);
        }

        if (SendsHeader)
        {
            request.Headers.Add(SignInApi.RequestHeader, "1");
        }

        if (body != null)
        {
            request.Content = body as HttpContent ?? JsonContent.Create(body, body.GetType(), options: _options);
        }

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
        if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            SetCookie = cookies.Single();
            var value = SetCookie.Split(';')[0].Split('=', 2)[1];
            Cookie = value.Length > 0 ? value : null;
        }

        return (response.StatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false));
    }

    public async Task<T> GetAsync<T>(string method, string address, object? body = null)
    {
        var (status, text) = await SendAsync(method, address, body).ConfigureAwait(false);
        Assert.True(status == HttpStatusCode.OK, $"{method} {address}: {status} {text}");
        return (T)JsonSerializer.Deserialize(text, typeof(T), ApiJsonContext.Default)!;
    }

    public Task<(HttpStatusCode Status, string Body)> SignInAsync(string? name, string? password, string? code) => SendAsync("POST", "api/sign-in/local", new PasswordSignIn(name, password, code));

    /// <summary>Chooses a password and an authenticator app on the set-up page that is open.</summary>
    public async Task<AuthenticatorApp> SetUpAsync(string password)
    {
        var info = await GetAsync<SetUpInfo>("GET", "api/set-up").ConfigureAwait(false);
        var app = new AuthenticatorApp(info.Key, clock ?? TimeProvider.System);

        // The code before the one of now, so the test can sign in with the next ones
        var answer = await GetAsync<SignInAnswer>("POST", "api/set-up", new SetUpRequest(password, app.GetCode(-1))).ConfigureAwait(false);
        Assert.Equal(SignInStep.Done, answer.Step);
        return app;
    }

    public async Task<HttpStatusCode> ReadAsync() => (await SendAsync("GET", "api/overview").ConfigureAwait(false)).Status;
}
