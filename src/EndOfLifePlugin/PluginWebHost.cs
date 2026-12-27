using System.Net;
using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.EndOfLifePlugin;

internal static class PluginWebHost
{
    public const string AddressOption = "endoflife-date";

    private const string DefaultAddress = "https://endoflife.date/api/v1/products/full";

    // The whole file has about 3 MB
    private const int MaximumBytes = 64 * 1024 * 1024;

    public static PluginDescription Description => new()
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
            [Description],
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
                services.AddSingleton(x => new ProductSource(
                    ReadAddress(x.GetRequiredService<IConfiguration>()[AddressOption]),
                    CreateClient(x.GetRequiredService<HttpMessageHandler>()),
                    x.GetRequiredService<TimeProvider>(),
                    x.GetRequiredService<ILogger<ProductSource>>()));
                configure?.Invoke(services);
            },
            endpoints => endpoints.MapGrpcService<LifecycleService>());

        // Fails now and not at the first request, when an option is wrong
        app.Services.GetRequiredService<ProductSource>();
        return app;
    }

    private static HttpClient CreateClient(HttpMessageHandler handler)
    {
        var client = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromMinutes(1), MaxResponseContentBufferSize = MaximumBytes };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Vardhall");
        return client;
    }

    private static Uri ReadAddress(string? text) =>
        Uri.TryCreate(text ?? DefaultAddress, UriKind.Absolute, out var address) && (address.Scheme is "https" or "http") && (address.UserInfo.Length == 0)
            ? address
            : throw new PluginException($"--{AddressOption} needs the whole address of the file with all the products, such as {DefaultAddress}.");
}
