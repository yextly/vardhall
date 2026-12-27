using System.Net;
using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.EndOfLifePlugin;

internal static class PluginWebHost
{
    public const string AddressOption = "endoflife-date";
    public const string ApisOption = "kubernetes-apis";

    private const string DefaultAddress = "https://endoflife.date/api/v1/products/full";
    private const string DefaultApisAddress = "https://raw.githubusercontent.com/FairwindsOps/pluto/master/versions.yaml";

    // The whole file has about 3 MB
    private const int MaximumBytes = 64 * 1024 * 1024;

    /// <summary>A plugin of its own, so each of the two sources can fail or be old without the other.</summary>
    public static PluginDescription Apis => new()
    {
        Id = "kubernetes-apis",
        Name = "Kubernetes APIs",
        ContractVersion = PluginServer.ContractVersion,
        Kinds = { PluginKind.Lifecycle },
    };

    public static PluginDescription Products => new()
    {
        Id = "endoflife-date",
        Name = "endoflife.date",
        ContractVersion = PluginServer.ContractVersion,
        Kinds = { PluginKind.Lifecycle },
    };

    /// <param name="args">The options of the user.</param>
    /// <param name="configure">Changes the services. For tests.</param>
    public static WebApplication Create(string[] args, Action<IServiceCollection>? configure = null)
    {
        var app = PluginServer.Create(
            args,
            [Products, Apis],
            services =>
            {
                services.AddSingleton(TimeProvider.System);
                services.AddSingleton<HttpMessageHandler>(_ => new SocketsHttpHandler
                {
                    // It reaches only the address that somebody chose
                    AllowAutoRedirect = false,
                    AutomaticDecompression = DecompressionMethods.All,
                    ConnectTimeout = TimeSpan.FromSeconds(10),
                });
                services.AddSingleton(x => CreateSource(x, "endoflife.date", AddressOption, DefaultAddress, file => ProductReader.Read(file)));
                services.AddSingleton(x => CreateSource(x, "The list of Pluto", ApisOption, DefaultApisAddress, DeprecatedApiReader.Read));
                configure?.Invoke(services);
            },
            endpoints => endpoints.MapGrpcService<LifecycleService>());

        // Fails now and not at the first request, when an option is wrong
        app.Services.GetRequiredService<DailySource<LifecycleProduct>>();
        app.Services.GetRequiredService<DailySource<DeprecatedApi>>();
        return app;
    }

    private static DailySource<T> CreateSource<T>(IServiceProvider services, string name, string option, string address, Func<byte[], IReadOnlyList<T>> read) => new(
        name,
        ReadAddress(option, services.GetRequiredService<IConfiguration>()[option], address),
        read,
        CreateClient(services.GetRequiredService<HttpMessageHandler>()),
        services.GetRequiredService<TimeProvider>(),
        services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DailySource).FullName!));

    private static HttpClient CreateClient(HttpMessageHandler handler)
    {
        var client = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromMinutes(1), MaxResponseContentBufferSize = MaximumBytes };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Vardhall");
        return client;
    }

    private static Uri ReadAddress(string option, string? text, string example) =>
        Uri.TryCreate(text ?? example, UriKind.Absolute, out var address) && (address.Scheme is "https" or "http") && (address.UserInfo.Length == 0)
            ? address
            : throw new PluginException($"--{option} needs the whole address of the file, such as {example}.");
}
