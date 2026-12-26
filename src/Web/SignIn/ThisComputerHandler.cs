using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Web.SignIn;

/// <summary>For a test installation without a sign-in. Everybody who can use this computer reads.</summary>
internal sealed class ThisComputerHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
        Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(Access.CreatePerson(Guid.Empty, "This computer", Role.Viewer), SessionHandler.Scheme)));
}
