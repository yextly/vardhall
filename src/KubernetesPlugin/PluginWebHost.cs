using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.KubernetesPlugin;

internal static class PluginWebHost
{
    public const string ListOption = "list";

    public static PluginDescription Kubernetes => new()
    {
        Id = "kubernetes",
        Name = "Kubernetes",
        ContractVersion = PluginServer.ContractVersion,
        Kinds = { PluginKind.Platform },
    };

    /// <param name="args">The options of the user.</param>
    /// <param name="configure">Changes the services. For tests.</param>
    public static WebApplication Create(string[] args, Action<IServiceCollection>? configure = null)
    {
        var app = PluginServer.Create(
            args,
            [Kubernetes],
            services =>
            {
                services.AddDailySource("The list of Pluto", ListOption, "https://raw.githubusercontent.com/FairwindsOps/pluto/master/versions.yaml", RetirementReader.Read);
                configure?.Invoke(services);
            },
            endpoints => endpoints.MapGrpcService<PlatformService>());

        // Fails now and not at the first request, when the option is wrong
        app.Services.GetRequiredService<DailySource<Retirement>>();
        return app;
    }
}
