using System.CommandLine;
using Yextly.Vardhall.Collector.Connection;

namespace Yextly.Vardhall.Collector.DependencyTrack;

/// <summary>The connection to Dependency-Track, from what the user gave to the command.</summary>
internal sealed class DependencyTrackConnection : IDisposable
{
    public const string KeyVariable = "VARDHALL_DEPENDENCY_TRACK_KEY";

    // A redirect could send the key to another server
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false });

    private DependencyTrackConnection(Uri address, string key)
    {
        Client = new DependencyTrackClient(_http, address, key);
        Hub = new DependencyTrackHub(Client);
    }

    public DependencyTrackClient Client { get; }

    public IHub Hub { get; }

    public static Option<string> CreateOption() => new("--dependency-track")
    {
        Description = $"The address of Dependency-Track. Its API key comes from the environment variable {KeyVariable}",
        Required = true,
    };

    public static DependencyTrackConnection Open(string address) => new(ConnectionSettings.ParseAddress("Dependency-Track", address), ConnectionSettings.ReadKey(KeyVariable));

    /// <summary>The words of a server are part of a message, and it can repeat what it was sent.</summary>
    public static string Redact(string message) =>
        Environment.GetEnvironmentVariable(KeyVariable)?.Trim() is { Length: > 0 } key ? message.Replace(key, "(key)", StringComparison.Ordinal) : message;

    public void Dispose() => _http.Dispose();
}
