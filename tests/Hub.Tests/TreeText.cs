using System.Text.RegularExpressions;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>For the tests about what "vardhall ls" shows, apart from the times.</summary>
internal static partial class TreeText
{
    public static string RemoveTimes(string text) => Times().Replace(text, x => x.Groups[1].Value == ", " ? ")" : "");

    [GeneratedRegex(@"(, |  \()(stays|until [0-9-]+)(, renewed [0-9-]+ by [^)]+)?\)")]
    private static partial Regex Times();
}
