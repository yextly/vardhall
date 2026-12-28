using System.Reflection;

namespace Yextly.Vardhall.Web.Client;

/// <summary>The version of Vardhall. The host and the pages are always from the same build.</summary>
public static class AppVersion
{
    public const string Releases = "https://github.com/yextly/vardhall/releases";

    // The compiler adds the commit after a plus sign
    public static string Current { get; } = typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
}
