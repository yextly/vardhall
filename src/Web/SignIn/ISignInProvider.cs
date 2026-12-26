using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Web.SignIn;

/// <summary>
/// Proves who a person is, and nothing more. Accounts, roles and sessions belong to Vardhall, so a new provider changes none of them. It has to
/// ask for a second factor itself.
/// </summary>
internal interface ISignInProvider
{
    /// <summary>Part of every link of an account, so it can never change.</summary>
    string Name { get; }

    /// <summary>What the page offers.</summary>
    SignInChoice Describe(string address);

    /// <summary>Adds its addresses. Anybody can reach them. A person who proved who they are gets in with <see cref="SessionService.StartAsync"/>.</summary>
    void Map(RouteGroupBuilder group);
}
