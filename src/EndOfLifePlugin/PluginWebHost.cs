using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.EndOfLifePlugin;

internal static class PluginWebHost
{
    public const string AddressOption = "endoflife-date";
    public const string ApisOption = "kubernetes-apis";

    private const string DefaultAddress = "https://endoflife.date/api/v1/products/full";
    private const string DefaultApisAddress = "https://raw.githubusercontent.com/FairwindsOps/pluto/master/versions.yaml";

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
                services.AddSingleton(_ => DailySource.CreateHandler());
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
        DailySource.ReadAddress(option, services.GetRequiredService<IConfiguration>()[option], address),
        read,
        DailySource.CreateClient(services.GetRequiredService<HttpMessageHandler>(), TimeSpan.FromMinutes(1)),
        services.GetRequiredService<TimeProvider>(),
        services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DailySource).FullName!));
}
