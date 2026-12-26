using System.Data.Common;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Web.Storage;

namespace Yextly.Vardhall.Web.SignIn;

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
        services.AddScoped<SessionService>();
        services.AddScoped<SetUpService>();
        services.AddScoped<KeyService>();
        services.AddHostedService<InstallationCheck>();
        services.AddSingleton<Maintenance>();
        services.AddHostedService(x => x.GetRequiredService<Maintenance>());
    }

    /// <summary>Also for the commands, which have no pages.</summary>
    public static void AddAccounts(IServiceCollection services, SignInSettings settings)
    {
        services.AddDbContext<VardhallDbContext>(x => x.UseNpgsql(settings.Database));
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
            .AddPasswordValidator<PasswordRules>()
            .AddTokenProvider<AuthenticatorTokenProvider<Account>>(TokenOptions.DefaultAuthenticatorProvider);
        services.AddScoped<AuditLog>();
        services.AddScoped<SessionService>();
        services.AddScoped<AccountService>();
        services.AddScoped<InstallationService>();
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
