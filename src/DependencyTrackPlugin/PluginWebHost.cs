using Google.Protobuf.WellKnownTypes;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.DependencyTrackPlugin;

internal static class PluginWebHost
{
    public const string AddressOption = "dependency-track";
    public const string KeyFileOption = "key-file";

    /// <summary>Short, because every upload changes what it says.</summary>
    public static readonly TimeSpan Validity = TimeSpan.FromMinutes(5);

    public static PluginDescription Description => new()
    {
        Id = "dependency-track",
        Name = "Dependency-Track",
        ContractVersion = PluginServer.ContractVersion,
        Kinds = { PluginKind.Inventory, PluginKind.CveFindings },
    };

    /// <param name="args">The options of the user.</param>
    /// <param name="configure">Changes the services. For tests.</param>
    public static WebApplication Create(string[] args, Action<IServiceCollection>? configure = null)
    {
        var app = PluginServer.Create(
            args,
            [Description],
            services =>
            {
                services.AddSingleton(x => DependencyTrackConnection.Open(x.GetRequiredService<IConfiguration>()[AddressOption] ?? throw new PluginException($"The address of Dependency-Track is missing. Add --{AddressOption} https://dependency-track.example.com.")));
                services.AddSingleton(x => x.GetRequiredService<DependencyTrackConnection>().Client);
                services.AddSingleton(x => x.GetRequiredService<DependencyTrackConnection>().Hub);
                services.AddSingleton(TimeProvider.System);
                services.AddSingleton<PreviewReader>();
                services.AddSingleton<CveReader>();
                services.AddSingleton<SourceLoads>();
                configure?.Invoke(services);
            },
            endpoints =>
            {
                endpoints.MapGrpcService<InventoryService>();
                endpoints.MapGrpcService<CveFindingsService>();
            });

        if (app.Configuration[KeyFileOption] is { Length: > 0 } file)
        {
            // Everything reads it from here, also what keeps it out of the logs
            Environment.SetEnvironmentVariable(DependencyTrackConnection.KeyVariable, File.ReadAllText(file));
        }

        // Fails now and not at the first request, when the address or the key is missing
        app.Services.GetRequiredService<DependencyTrackClient>();
        return app;
    }

    // Read just now, so there is no other time to say
    public static Validity CreateValidity(TimeSpan time) => new() { ValidFor = time.ToDuration() };

    /// <param name="exception">What went wrong. Its address and the words of Dependency-Track go to the log only.</param>
    /// <param name="message">What went wrong, for people.</param>
    public static PluginException Explain(HubException exception, string message) =>
        new(message, new HubException(DependencyTrackConnection.Redact(exception.Message)), exception.CanPassByItself)
        {
            Failure = CreateFailure(exception),
        };

    /// <returns>Null when a list changed while it was read, because nothing is wrong with the source then.</returns>
    public static SourceFailure? CreateFailure(HubException exception) => exception.IsIncomplete ? null
        // The status of a proxy is only in the exception of .NET
        : SourceFailures.Create(Description.Name, exception.InnerException, exception.StatusCode ?? (exception.InnerException as HttpRequestException)?.StatusCode, TimeProvider.System.GetUtcNow());
}
