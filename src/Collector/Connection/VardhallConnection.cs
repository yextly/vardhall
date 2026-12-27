using System.CommandLine;

namespace Yextly.Vardhall.Collector.Connection;

/// <summary>The connection to the hub, from what the user gave to the command.</summary>
internal sealed class VardhallConnection : IDisposable
{
    public const string AddressOption = "--hub";
    public const string KeyVariable = "VARDHALL_HUB_KEY";

    // A redirect could send the key to another server. Each request has a limit of its own
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };

    private VardhallConnection(Uri address, string key)
    {
        Client = new VardhallClient(_http, address, key);
    }

    public VardhallClient Client { get; }

    /// <param name="purpose">What the key has to be for, as the page "Keys" says it.</param>
    public static Option<string> CreateOption(string purpose) => new(AddressOption)
    {
        Description = $"The address of Vardhall. Its key for \"{purpose}\" comes from the environment variable {KeyVariable}",
        Required = true,
    };

    public static VardhallConnection Open(string address) => new(ConnectionSettings.ParseAddress("Vardhall", address), ConnectionSettings.ReadKey(KeyVariable));

    public void Dispose() => _http.Dispose();
}
