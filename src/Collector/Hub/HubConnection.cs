using System.CommandLine;

namespace Yextly.Vardhall.Collector.Hub;

/// <summary>The connection to the hub, from what the user gave to the command.</summary>
internal sealed class HubConnection : IDisposable
{
    public const string KeyVariable = "VARDHALL_HUB_KEY";

    // A redirect could send the key to another server
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false });

    private HubConnection(Uri address, string key)
    {
        Client = new DependencyTrackClient(_http, address, key);
        Hub = new DependencyTrackHub(Client);
    }

    public DependencyTrackClient Client { get; }

    public IHub Hub { get; }

    public static Option<string> CreateOption() => new("--hub")
    {
        Description = $"The address of Dependency-Track. Its API key comes from the environment variable {KeyVariable}",
        Required = true,
    };

    public static HubConnection Open(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || (uri.Scheme is not ("https" or "http")))
        {
            throw new HubException("The address of the hub has to start with https:// or http://.");
        }

        // The address is part of the messages, so a password in it would end in a log
        if ((uri.UserInfo.Length > 0) || (uri.Query.Length > 0) || (uri.Fragment.Length > 0))
        {
            throw new HubException("The address of the hub cannot have a user name, a password, a query or a fragment.");
        }

        // A key read from a file often ends with a new line
        var key = Environment.GetEnvironmentVariable(KeyVariable)?.Trim();
        return !string.IsNullOrEmpty(key) && key.All(x => x is > ' ' and <= '~')
            ? new HubConnection(uri, key)
            : throw new HubException($"The environment variable {KeyVariable} has no valid API key.");
    }

    public void Dispose() => _http.Dispose();
}
