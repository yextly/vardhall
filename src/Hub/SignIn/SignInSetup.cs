using System.Data.Common;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.Decisions;
using Yextly.Vardhall.Hub.Expiry;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Rules;
using Yextly.Vardhall.Hub.Storage;

namespace Yextly.Vardhall.Hub.SignIn;

/// <summary>Registers what the sign-in needs, and guards every request.</summary>
internal static class SignInSetup
{
    public static void AddServices(IServiceCollection services, SignInSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        services.AddSingleton(settings);
        services.Configure<AuthorizationOptions>(Access.Configure);
        services.AddAuthorization();

        var authentication = services.AddAuthentication(SessionHandler.Scheme);
        if (!settings.IsOn)
        {
            authentication.AddScheme<AuthenticationSchemeOptions, ThisComputerHandler>(SessionHandler.Scheme, null);
            return;
        }

        authentication.AddScheme<AuthenticationSchemeOptions, SessionHandler>(SessionHandler.Scheme, null);
        AddAccounts(services, settings);
        services.AddSingleton<ISignInProvider, LocalProvider>();
        services.AddSingleton<SignInLimits>();
        services.AddRateLimiter(SignInLimits.Configure);
        services.AddScoped<SessionService>();
        services.AddScoped<SetUpService>();
        services.AddScoped<KeyService>();
        services.AddScoped<DecisionService>();
        services.AddScoped<ExceptionService>();
        services.AddScoped<RuleService>();
        services.AddScoped<OwnRuleService>();
        services.AddScoped<RuleFileService>();
        services.AddScoped<LimitService>();
        services.AddScoped<ExpiryService>();
        services.AddHostedService<InstallationCheck>();
        services.AddSingleton<Maintenance>();
        services.AddHostedService(x => x.GetRequiredService<Maintenance>());
        services.AddSingleton<AttackWatch>();
        services.AddHostedService(x => x.GetRequiredService<AttackWatch>());
        services.AddSingleton<RuleFileWatch>();
        services.AddHostedService(x => x.GetRequiredService<RuleFileWatch>());
    }

    /// <summary>Also for the commands, which have no pages.</summary>
    public static void AddAccounts(IServiceCollection services, SignInSettings settings)
    {
        services.AddDbContext<VardhallDbContext>(x => x.UseNpgsql(settings.Database));
        services.Configure<PasswordHasherOptions>(x => x.IterationCount = PasswordRules.HashRounds);
        // One for all, also for the check of an account that does not exist
        services.AddSingleton<IPasswordHasher<Account>, PasswordHasher<Account>>();
        services.AddIdentityCore<Account>(x =>
            {
                x.Password.RequiredLength = PasswordRules.MinimumLength;
                x.Password.RequiredUniqueChars = PasswordRules.MinimumDifferentCharacters;
                x.Password.RequireDigit = false;
                x.Password.RequireLowercase = false;
                x.Password.RequireUppercase = false;
                x.Password.RequireNonAlphanumeric = false;
            })
            .AddEntityFrameworkStores<VardhallDbContext>()
            .AddPasswordValidator<PasswordRules>();
        services.AddScoped<AuditLog>();
        services.AddScoped<SessionService>();
        services.AddScoped<AccountService>();
        services.AddScoped<InstallationService>();
    }

    /// <summary>Finds out who a request is from, when it comes through a proxy that the settings name.</summary>
    public static void UseProxy(WebApplication app, SignInSettings settings)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(settings);

        // The framework has a switch of its own, which believes everybody
        if (string.Equals(app.Configuration["ForwardedHeaders_Enabled"], "true", StringComparison.OrdinalIgnoreCase))
        {
            throw new WebHostException($"ASPNETCORE_FORWARDEDHEADERS_ENABLED believes the headers of everybody. Remove it, and name the network of the proxy with --{SignInSettings.ProxyNetworkOption}.");
        }

        if (settings.ProxyNetworks.Count == 0)
        {
            var isReported = 0;
            app.Use((context, next) =>
            {
                if (context.Request.Headers.ContainsKey(ForwardedHeadersDefaults.XForwardedForHeaderName) && (Interlocked.Exchange(ref isReported, 1) == 0))
                {
                    Log.ProxyIsNotNamed(app.Logger, SignInSettings.ProxyNetworkOption);
                }

                return next(context);
            });
            return;
        }

        // Any number of proxies, as long as each of them is in a known network
        var options = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor, ForwardLimit = null };
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var network in settings.ProxyNetworks)
        {
            options.KnownIPNetworks.Add(network);
        }

        app.UseForwardedHeaders(options);
    }

    /// <summary>Refuses a change that another web site sent with the cookie of the person.</summary>
    public static Task RefuseForgedAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var request = context.Request;
        var changes = !HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method) && !HttpMethods.IsOptions(request.Method);
        return changes && (request.Headers.Authorization.Count == 0) && (request.Headers[SignInApi.RequestHeader].Count == 0)
            ? SignInApi.Fail(StatusCodes.Status403Forbidden, $"A change needs the header {SignInApi.RequestHeader}.").ExecuteAsync(context)
            : next(context);
    }

    /// <summary>Without the database nobody can be recognized, so nobody gets in.</summary>
    public static async Task ReportDatabaseAsync(HttpContext context, RequestDelegate next, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(next);

        try
        {
            await next(context).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsFromDatabase(ex) && !context.Response.HasStarted)
        {
            Log.DatabaseFailed(logger, ex);
            context.Response.Clear();
            await SignInApi.Fail(StatusCodes.Status503ServiceUnavailable, "The accounts cannot be read at the moment, so nobody can get in. Try again later.").ExecuteAsync(context).ConfigureAwait(false);
        }
    }

    public static bool IsFromDatabase(Exception? exception) => (exception is DbException) || ((exception is DbUpdateException or InvalidOperationException) && IsFromDatabase(exception.InnerException));
}
