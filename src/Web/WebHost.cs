using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;
using Yextly.Vardhall.Collector.Hub;
using Yextly.Vardhall.Web.Client.Contracts;
using Yextly.Vardhall.Web.Reading;

namespace Yextly.Vardhall.Web;

internal static class WebHost
{
    public const string HubOption = "hub";
    public const string SignInOption = "behind-sign-in";

    // Blazor needs wasm-unsafe-eval to start WebAssembly. It does not allow eval of JavaScript
    private const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self'; img-src 'self'; font-src 'self'; connect-src 'self'; manifest-src 'self'; "
        + "base-uri 'self'; form-action 'self'; frame-ancestors 'none'";

    /// <param name="args">The options of the user.</param>
    /// <param name="configure">Changes the services. For tests.</param>
    public static WebApplication Create(string[] args, Action<IServiceCollection>? configure = null)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = args,
            ApplicationName = typeof(WebHost).Assembly.GetName().Name,
            // Next to the program, so it can be started from any folder
            ContentRootPath = AppContext.BaseDirectory,
        });

        // The files of the pages are in other folders until the host is published
        builder.WebHost.UseStaticWebAssets();
        builder.WebHost.ConfigureKestrel(x => x.AddServerHeader = false);
        // Otherwise every request is a line, with what was searched
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.Services.ConfigureHttpJsonOptions(x =>
        {
            x.SerializerOptions.TypeInfoResolverChain.Insert(0, ApiJsonContext.Default);
            // Names come from others, so no answer has HTML in it, not even as text
            x.SerializerOptions.Encoder = JavaScriptEncoder.Default;
        });
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(x => HubConnection.Open(x.GetRequiredService<IConfiguration>()[HubOption] ?? throw new WebHostException($"The address of Dependency-Track is missing. Add --{HubOption} https://hub.example.com.")));
        builder.Services.AddSingleton(x => x.GetRequiredService<HubConnection>().Client);
        builder.Services.AddSingleton(x => x.GetRequiredService<HubConnection>().Hub);
        builder.Services.AddSingleton<HubReader>();

        // Without a sign-in, another web site must not reach the pages through a name that leads to this computer
        var isBehindSignIn = IsBehindSignIn(builder.Configuration[SignInOption]);
        var hosts = isBehindSignIn ? builder.Configuration["AllowedHosts"]?.Split(';', StringSplitOptions.RemoveEmptyEntries) ?? ["*"] : ["localhost", "127.0.0.1", "[::1]"];
        builder.Services.AddHostFiltering(x => x.AllowedHosts = hosts);
        if (!isBehindSignIn)
        {
            foreach (var other in builder.Services.Where(x => (x.ServiceType == typeof(IConnectionListenerFactory)) || (x.ServiceType == typeof(IMultiplexedConnectionListenerFactory))).ToList())
            {
                builder.Services.Remove(other);
            }

            builder.Services.AddSingleton<IConnectionListenerFactory>(x => new LoopbackListenerFactory(ActivatorUtilities.CreateInstance<SocketTransportFactory>(x)));
        }

        configure?.Invoke(builder.Services);
        var app = builder.Build();

        // Fails now and not at the first page, when the address or the key is missing
        app.Services.GetRequiredService<DependencyTrackClient>();

        app.UseHostFiltering();
        app.Use(AddHeadersAsync);
        Api.Map(app.MapGroup("/api"));
        app.MapStaticAssets();
        app.MapFallbackToFile("index.html");
        return app;
    }

    private static Task AddHeadersAsync(HttpContext context, RequestDelegate next)
    {
        var headers = context.Response.Headers;
        headers.ContentSecurityPolicy = ContentSecurityPolicy;
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";
        headers["Cross-Origin-Opener-Policy"] = "same-origin";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        return next(context);
    }

    // Anything unclear stops the start, because the wrong guess opens the pages to everybody
    private static bool IsBehindSignIn(string? value) => value switch
    {
        null => false,
        _ when bool.TryParse(value, out var result) => result,
        _ => throw new WebHostException($"--{SignInOption} has to be true or false."),
    };
}
