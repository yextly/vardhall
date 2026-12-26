using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Yextly.Vardhall.Web.Client.Contracts;
using Yextly.Vardhall.Web.SignIn;

namespace Yextly.Vardhall.Web.Tests;

/// <summary>A second provider that knows nothing about passwords. It shows that another one needs no change anywhere else.</summary>
internal sealed class InventedProvider : ISignInProvider
{
    public string Name => "invented";

    public SignInChoice Describe(string address) => new(Name, "The invented company", SignInKind.Redirect, address);

    /// <summary>Believes everything, as if the company had checked it.</summary>
    public void Map(RouteGroupBuilder group) => group.MapPost("", async (InventedPerson person, HttpContext context, SessionService sessions) =>
        await sessions.StartAsync(context, new ProvenIdentity(Name, person.Subject)).ConfigureAwait(false) ? Results.Ok() : Results.StatusCode(StatusCodes.Status401Unauthorized));

    internal sealed record InventedPerson(string Subject, string Name, string Email);
}
