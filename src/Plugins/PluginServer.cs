using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Plugins;

/// <summary>The part that is the same in every plugin of ours: the key, the description, and what a failure says.</summary>
public static class PluginServer
{
    public const string KeyVariable = "VARDHALL_PLUGIN_KEY";
    public const int ContractVersion = 1;

    /// <param name="args">The options of the user.</param>
    /// <param name="plugins">What this container holds.</param>
    /// <param name="addServices">Adds what the plugins need.</param>
    /// <param name="mapServices">Adds the services of the contract that they offer.</param>
    /// <exception cref="PluginException">There is no usable key.</exception>
    public static WebApplication Create(string[] args, IReadOnlyList<PluginDescription> plugins, Action<IServiceCollection> addServices, Action<IEndpointRouteBuilder> mapServices)
    {
        ArgumentNullException.ThrowIfNull(plugins);
        ArgumentNullException.ThrowIfNull(addServices);
        ArgumentNullException.ThrowIfNull(mapServices);

        var key = ReadKey();
        var builder = WebApplication.CreateSlimBuilder(args);
        builder.WebHost.UseKestrelHttpsConfiguration();
        builder.WebHost.ConfigureKestrel(x =>
        {
            x.AddServerHeader = false;
            // gRPC needs HTTP/2, which without a certificate works only when nothing else is offered
            x.ConfigureEndpointDefaults(e => e.Protocols = HttpProtocols.Http2);
        });
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        // It repeats what the interceptor says, and every refused key
        builder.Logging.AddFilter("Grpc", LogLevel.None);
        builder.Services.AddSingleton(new PluginKey(key));
        builder.Services.AddSingleton(new PluginList(plugins));
        builder.Services.AddGrpc(x =>
        {
            x.EnableDetailedErrors = false;
            x.Interceptors.Add<PluginInterceptor>();
        });
        addServices(builder.Services);

        var app = builder.Build();
        app.MapGrpcService<PluginHostService>();
        mapServices(app);
        return app;
    }

    /// <summary>The key that Vardhall and its plugins share.</summary>
    /// <exception cref="PluginException">There is no usable key.</exception>
    public static string ReadKey()
    {
        // A key read from a file often ends with a new line
        var key = Environment.GetEnvironmentVariable(KeyVariable)?.Trim();
        return (key?.Length >= PluginKey.MinimumLength) && key.All(x => x is > ' ' and <= '~')
            ? key
            : throw new PluginException($"The environment variable {KeyVariable} needs a random key of at least {PluginKey.MinimumLength} characters. Vardhall and its plugins get the same one.");
    }

    private sealed class PluginHostService(PluginList plugins) : PluginHost.PluginHostBase
    {
        public override Task<HostDescription> Describe(DescribeRequest request, ServerCallContext context) => Task.FromResult(new HostDescription { Plugins = { plugins.All } });
    }
}
