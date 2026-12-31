using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

public sealed class AccessTests
{
    private const string Reading = "risks.read inventory.read rules.read limits.read plugins.read";
    private const string Editing = $"{Reading} decisions.write exceptions.write rules.write";

    [Theory]
    [InlineData(Role.Viewer, Reading)]
    [InlineData(Role.Editor, Editing)]
    [InlineData(Role.Administrator, $"{Editing} rules.activate limits.write expiry.write plugins.details accounts.manage keys.manage audit.read")]
    public void ARoleHasExactlyTheseClaims(Role role, string expected) => Assert.Equal(expected, GetClaims(Access.CreatePerson(Guid.NewGuid(), "ada", role)));

    [Theory]
    [InlineData(KeyPurpose.Upload, "sboms.upload")]
    [InlineData(KeyPurpose.Read, Reading)]
    [InlineData(KeyPurpose.Mark, "links.write")]
    [InlineData(KeyPurpose.Retire, "builds.retire")]
    public void AKeyHasExactlyTheseClaims(KeyPurpose purpose, string expected) => Assert.Equal(expected, GetClaims(Access.CreateKey("pipeline", purpose)));

    [Fact]
    public void ANewRoleOrPurposeStartsWithoutClaims()
    {
        Assert.Empty(Access.GetPermissions((Role)99));
        Assert.Empty(Access.GetPermissions((KeyPurpose)99));
        Assert.Empty(GetClaims(Access.CreateSetUp(Guid.NewGuid())));
    }

    [Fact]
    public async Task AnAddressThatNamesNothingIsRefusedForEverybody()
    {
        var services = new ServiceCollection().AddLogging().AddAuthorization(Access.Configure).BuildServiceProvider();
        await using (services)
        {
            var authorization = services.GetRequiredService<IAuthorizationService>();
            var policies = services.GetRequiredService<IAuthorizationPolicyProvider>();
            var administrator = Access.CreatePerson(Guid.NewGuid(), "ada", Role.Administrator);

            var address = new DefaultHttpContext();
            address.SetEndpoint(new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("api/new"), 0, null, null));

            Assert.False((await authorization.AuthorizeAsync(administrator, address, (await policies.GetFallbackPolicyAsync())!)).Succeeded);
            Assert.False((await authorization.AuthorizeAsync(administrator, null, await policies.GetDefaultPolicyAsync())).Succeeded);
            Assert.True((await authorization.AuthorizeAsync(administrator, null, Permissions.AccountsManage)).Succeeded);
        }
    }

    /// <summary>The fallback also counts where no address matched.</summary>
    [Fact]
    public async Task OnlyReadersLearnThatAnAddressDoesNotExist()
    {
        await using var host = await SignInHost.StartAsync();
        // Known, but reads nothing yet
        var newcomer = host.CreateVisitor();
        await newcomer.SignInAsync("admin", host.FirstPassword, null);
        Assert.Equal(HttpStatusCode.Forbidden, (await newcomer.SendAsync("GET", "missing.js")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await newcomer.SendAsync("POST", "health")).Status);

        var (administrator, _) = await host.SignInFirstAsync();
        var (viewer, _, _) = await host.AddAsync(administrator, "ada", Role.Viewer);
        var stranger = host.CreateVisitor();

        Assert.Equal(HttpStatusCode.NotFound, (await viewer.SendAsync("GET", "missing.js")).Status);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await viewer.SendAsync("POST", "health")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.SendAsync("GET", "missing.js")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.SendAsync("POST", "health")).Status);
    }

    // Whoever adds an address to the API has to decide here what it needs
    [Fact]
    public async Task EachAddressAsksForItsClaim()
    {
        await using var host = await SignInHost.StartAsync();

        var actual = host.Services.GetServices<EndpointDataSource>().SelectMany(x => x.Endpoints).OfType<RouteEndpoint>()
            .Where(x => x.RoutePattern.RawText!.Trim('/').StartsWith("api", StringComparison.Ordinal))
            .Select(x => $"{string.Join(',', x.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"])} {x.RoutePattern.RawText!.Trim('/')}: {Describe(x.Metadata)}")
            .Order(StringComparer.Ordinal);

        Assert.Equal(
        [
            "* api/{**rest}: Reader",
            "DELETE api/decisions/{id:guid}: decisions.write",
            "DELETE api/exceptions/{id:guid}: exceptions.write",
            "DELETE api/keys/{id:guid}: keys.manage",
            "DELETE api/rules/own/{id:guid}: rules.write",
            "DELETE api/session: Person",
            "GET api/accounts: accounts.manage",
            "GET api/audit: audit.read",
            "GET api/builds/{id:guid}: inventory.read",
            "GET api/environment: inventory.read",
            "GET api/environments: inventory.read",
            "GET api/exceptions: risks.read",
            "GET api/expiry: risks.read",
            "GET api/false-alarm-checks: rules.read",
            "GET api/keys: keys.manage",
            "GET api/limits: Reader",
            "GET api/overview: risks.read",
            "GET api/platforms/{id}: risks.read",
            "GET api/platforms: risks.read",
            "GET api/plugins: plugins.read",
            "GET api/products: inventory.read",
            "GET api/rules/own/file: rules.read",
            "GET api/rules/own: rules.read",
            "GET api/rules: rules.read",
            "GET api/search: inventory.read",
            "GET api/session: Person",
            "GET api/set-up: SetUp",
            "GET api/sign-in: open",
            "GET api/support-line: risks.read",
            "GET api/support: risks.read",
            "GET api/v1/affected: risks.read",
            "GET api/v1/items: inventory.read",
            "GET api/v1/uploads/{id:guid}: sboms.upload",
            "GET api/vms: inventory.read",
            "GET api/vulnerabilities: risks.read",
            "GET api/vulnerability: risks.read",
            "PATCH api/accounts/{id:guid}: accounts.manage",
            "POST api/accounts/{id:guid}/link: accounts.manage",
            "POST api/accounts: accounts.manage",
            "POST api/decisions/several: decisions.write",
            "POST api/decisions: decisions.write",
            "POST api/exceptions/{id:guid}/review: exceptions.write",
            "POST api/exceptions: exceptions.write",
            "POST api/keys: keys.manage",
            "POST api/link: open",
            "POST api/rules/own/file: rules.write",
            "POST api/rules/own/preview: rules.write",
            "POST api/rules/own: rules.write",
            "POST api/set-up: SetUp",
            "POST api/sign-in/local: open",
            "POST api/v1/links/remove: links.write",
            "POST api/v1/links: links.write",
            "POST api/v1/renewals: links.write",
            "POST api/v1/retirements: builds.retire",
            "POST api/v1/uploads: sboms.upload",
            "PUT api/expiry: expiry.write",
            "PUT api/limits: limits.write",
            "PUT api/rules/own/{id:guid}/mode: rules.write",
            "PUT api/rules/own/{id:guid}: rules.write",
            "PUT api/rules/{kind}: rules.write",
        ], actual);
    }

    private static string GetClaims(ClaimsPrincipal user) => string.Join(' ', user.FindAll(Access.PermissionClaim).Select(x => x.Value));

    private static string Describe(EndpointMetadataCollection metadata) =>
        metadata.GetMetadata<IAllowAnonymous>() != null ? "open" : string.Join('+', metadata.GetOrderedMetadata<IAuthorizeData>().Select(x => x.Policy ?? "nothing"));
}
