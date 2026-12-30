using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;
using Yextly.Vardhall.Hub.Commands;
using Yextly.Vardhall.Hub.Decisions;
using Yextly.Vardhall.Hub.Expiry;
using Yextly.Vardhall.Hub.FalseAlarms;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Rules;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub;

internal static class WebHost
{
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
        // The reader says which plugin failed. These lines have its address in them
        builder.Logging.AddFilter("Grpc", LogLevel.None);
        builder.Logging.AddFilter("System.Net.Http", LogLevel.None);
        // Whoever asked the database reports what went wrong
        builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.None);
        builder.Services.ConfigureHttpJsonOptions(x =>
        {
            x.SerializerOptions.TypeInfoResolverChain.Insert(0, ApiJsonContext.Default);
            // Names come from others, so no answer has HTML in it, not even as text
            x.SerializerOptions.Encoder = JavaScriptEncoder.Default;
        });
        builder.Services.AddSingleton(TimeProvider.System);
        // Fails now and not at the first page, when an address or the key is missing
        builder.Services.AddSingleton(PluginSettings.Read(builder.Configuration));
        builder.Services.AddSingleton<SbomReceiver>();
        builder.Services.AddSingleton<LinkState>();
        builder.Services.AddSingleton<LinkWorker>();
        builder.Services.AddHostedService(x => x.GetRequiredService<LinkWorker>());
        builder.Services.AddSingleton<LinkService>();

        var signIn = SignInSettings.Read(builder.Configuration, builder.Environment);
        SignInSetup.AddServices(builder.Services, signIn);

        // Without a sign-in there is no database
        builder.Services.AddSingleton(typeof(IAnswerStore), signIn.IsOn ? typeof(DatabaseAnswerStore) : typeof(MemoryAnswerStore));
        builder.Services.AddSingleton(typeof(IPlaceStore), signIn.IsOn ? typeof(DatabasePlaceStore) : typeof(MemoryPlaceStore));
        builder.Services.AddSingleton(typeof(IExpiryStore), signIn.IsOn ? typeof(DatabaseExpiryStore) : typeof(MemoryExpiryStore));
        builder.Services.AddSingleton<ExpiryRound>();
        builder.Services.AddSingleton<RenewService>();
        builder.Services.AddSingleton<RetireService>();
        builder.Services.AddSingleton(typeof(IEarlierEnvironments), signIn.IsOn ? typeof(DatabaseEarlierEnvironments) : typeof(NoEarlierEnvironments));
        builder.Services.AddSingleton(typeof(IContainerContents), signIn.IsOn ? typeof(DatabaseContainerContents) : typeof(MemoryContainerContents));
        builder.Services.AddSingleton(typeof(IVmStore), signIn.IsOn ? typeof(DatabaseVmStore) : typeof(MemoryVmStore));
        builder.Services.AddSingleton<VmUploads>();
        builder.Services.AddSingleton<LimitCache>();
        builder.Services.AddScoped<RequestLimits>();
        builder.Services.AddSingleton<AnswerCache>();
        builder.Services.AddSingleton<HubReader>();
        builder.Services.AddSingleton(FalseAlarmSettings.Read(builder.Configuration));
        builder.Services.AddSingleton<FalseAlarmReader>();
        builder.Services.AddSingleton<RuleCache>();
        builder.Services.AddSingleton(RuleDirectory.Read(builder.Configuration, signIn.IsOn));
        builder.Services.AddScoped<DecisionReader>();
        builder.Services.AddScoped<ExceptionReader>();
        builder.Services.AddSingleton(SupportSettings.Read(builder.Configuration));
        builder.Services.AddSingleton<SupportReader>();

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
        if (signIn is { IsOn: true, NeedsSecondFactor: false })
        {
            Log.TestModeIsOn(app.Logger, SignInSettings.TestModeOption);
        }

        SignInSetup.UseProxy(app, signIn);
        app.UseHostFiltering();
        app.Use(AddHeadersAsync);
        app.UseWhen(x => x.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase), api =>
        {
            api.Use((context, next) => SignInSetup.ReportDatabaseAsync(context, next, app.Logger));
            api.Use(SignInSetup.RefuseForgedAsync);
        });
        if (signIn.IsOn)
        {
            app.UseRateLimiter();
        }

        app.UseAuthentication();
        app.UseAuthorization();

        var group = app.MapGroup("/api");
        SignInApi.Map(group, signIn, app.Services.GetServices<ISignInProvider>());
        CommandApi.Map(group);
        DecisionApi.Map(group, signIn);
        ExceptionApi.Map(group, signIn);
        ExpiryApi.Map(group, signIn);
        RuleApi.Map(group, signIn);
        LimitApi.Map(group, signIn);
        Api.Map(group, signIn);
        app.MapGet("/health", GetHealthAsync).AllowAnonymous();
        // Before the session is looked up, so it never needs the database
        app.MapGet("/alive", () => Results.Ok()).ShortCircuit();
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
