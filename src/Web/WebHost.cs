using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Web.Client.Contracts;
using Yextly.Vardhall.Web.Reading;
using Yextly.Vardhall.Web.SignIn;
using Yextly.Vardhall.Web.Storage;

namespace Yextly.Vardhall.Web;

internal static class WebHost
{
    public const string DependencyTrackOption = "dependency-track";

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
        builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);
        // A refused request is the normal start of every visit
        builder.Logging.AddFilter(typeof(SessionHandler).FullName, LogLevel.Warning);
        // Whoever asked the database reports what went wrong
        builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.None);
        builder.Services.ConfigureHttpJsonOptions(x =>
        {
            x.SerializerOptions.TypeInfoResolverChain.Insert(0, ApiJsonContext.Default);
            // Names come from others, so no answer has HTML in it, not even as text
            x.SerializerOptions.Encoder = JavaScriptEncoder.Default;
        });
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(x => DependencyTrackConnection.Open(x.GetRequiredService<IConfiguration>()[DependencyTrackOption] ?? throw new WebHostException($"The address of Dependency-Track is missing. Add --{DependencyTrackOption} https://hub.example.com.")));
        builder.Services.AddSingleton(x => x.GetRequiredService<DependencyTrackConnection>().Client);
        builder.Services.AddSingleton(x => x.GetRequiredService<DependencyTrackConnection>().Hub);
        builder.Services.AddSingleton<HubReader>();

        var signIn = SignInSettings.Read(builder.Configuration, builder.Environment);
        SignInSetup.AddServices(builder.Services, signIn);

        // Without a sign-in, another web site must not reach the pages through a name that leads to this computer
        var hosts = signIn.IsOn ? builder.Configuration["AllowedHosts"]?.Split(';', StringSplitOptions.RemoveEmptyEntries) ?? ["*"] : ["localhost", "127.0.0.1", "[::1]"];
        builder.Services.AddHostFiltering(x => x.AllowedHosts = hosts);
        if (!signIn.IsOn)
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
        app.UseWhen(x => x.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase), api =>
        {
            api.Use((context, next) => SignInSetup.ReportDatabaseAsync(context, next, app.Logger));
            api.Use(SignInSetup.RefuseForgedAsync);
        });
        app.UseAuthentication();
        app.UseAuthorization();

        var group = app.MapGroup("/api");
        SignInApi.Map(group, signIn, app.Services.GetServices<ISignInProvider>());
        Api.Map(group);
        app.MapGet("/health", GetHealthAsync).AllowAnonymous();
        // The files of the pages are the same for everybody. What they show comes from the addresses above
        app.MapStaticAssets().AllowAnonymous();
        app.MapFallbackToFile("index.html").AllowAnonymous();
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

    private static async Task<IResult> GetHealthAsync(SignInSettings settings, IServiceProvider services, CancellationToken cancellationToken) =>
        !settings.IsOn || await services.GetRequiredService<VardhallDbContext>().Database.CanConnectAsync(cancellationToken).ConfigureAwait(false)
            ? Results.Ok()
            : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
}
