using Microsoft.AspNetCore.Identity;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Storage;

/// <summary>A person. What proves who it is belongs to the providers, and is connected by a link.</summary>
internal sealed class Account : IdentityUser<Guid>
{
    public Role Role { get; set; }

    public bool IsBlocked { get; set; }

    /// <summary>The password was generated, so it opens nothing but the page to choose another.</summary>
    public bool HasGeneratedPassword { get; set; }

    /// <summary>Also set when an administrator creates or unblocks the account, or makes a personal link, so it has time to be used.</summary>
    public DateTimeOffset LastActivity { get; set; }

    public DateTimeOffset? LastSignIn { get; set; }

    /// <summary>The time step of the last code that was used. A code is valid for more than a minute, so somebody who saw it could use it again.</summary>
    public long? LastCodeStep { get; set; }

    /// <summary>Wrong codes after the right password, since the last time that the person got in. Rounded up to a multiple of five by each lock. Somebody else can have the password then.</summary>
    public int WrongCodes { get; set; }
}
