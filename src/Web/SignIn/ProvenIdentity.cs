namespace Yextly.Vardhall.Web.SignIn;

/// <summary>What a provider ends with. Nothing else of it reaches the rest of the host.</summary>
/// <param name="Provider">The name of the provider.</param>
/// <param name="Subject">The permanent id of the person there. Never a name or an email address, because those can go to somebody else.</param>
internal sealed record ProvenIdentity(string Provider, string Subject);
