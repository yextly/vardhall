using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.EndOfLifePlugin;

internal static class PluginWebHost
{
    public const string AddressOption = "endoflife-date";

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
            [Products],
            services =>
            {
                services.AddDailySource("endoflife.date", AddressOption, "https://endoflife.date/api/v1/products/full", file => ProductReader.Read(file));
                configure?.Invoke(services);
            },
            endpoints => endpoints.MapGrpcService<LifecycleService>());

        // Fails now and not at the first request, when the option is wrong
        app.Services.GetRequiredService<DailySource<LifecycleProduct>>();
        return app;
    }
}
