using System.Globalization;

namespace Yextly.Vardhall.Hub.FalseAlarms;

/// <summary>Compares the versions of packages as dpkg does. See "Sorting algorithm" in the manual page deb-version.</summary>
internal static class DebianVersion
{
    /// <returns>Below zero when the first one is older. Null when one of them is no such version.</returns>
    public static int? Compare(string first, string second)
    {
        if ((Split(first) is not { } a) || (Split(second) is not { } b))
        {
            return null;
        }

        return a.Epoch != b.Epoch ? a.Epoch.CompareTo(b.Epoch)
            : ComparePart(a.Upstream, b.Upstream) is not 0 and var upstream ? upstream
            : ComparePart(a.Revision, b.Revision);
    }

    /// <summary>The version of the software itself, without the epoch and without what the distribution added.</summary>
    /// <returns>Null when it is no version.</returns>
    public static string? GetUpstream(string version) => Split(version)?.Upstream;

    /// <summary>The number before the colon, or 0. Null when it is no such version.</summary>
    public static int? GetEpoch(string version) => Split(version)?.Epoch;

    private static (int Epoch, string Upstream, string Revision)? Split(string version)
    {
        ArgumentNullException.ThrowIfNull(version);

        var colon = version.IndexOf(':', StringComparison.Ordinal);
        var epoch = 0;
        if ((colon >= 0) && !int.TryParse(version.AsSpan(0, colon), NumberStyles.None, CultureInfo.InvariantCulture, out epoch))
        {
            return null;
        }

        var rest = version[(colon + 1)..];
        var hyphen = rest.LastIndexOf('-');
        var (upstream, revision) = hyphen < 0 ? (rest, "") : (rest[..hyphen], rest[(hyphen + 1)..]);
        return (upstream.Length > 0) && char.IsAsciiDigit(upstream[0]) && rest.All(x => char.IsAsciiLetterOrDigit(x) || (x is '.' or '+' or '-' or '~' or ':')) ? (epoch, upstream, revision) : null;
    }

    // Text and numbers in turns, the text first
    private static int ComparePart(string first, string second)
    {
        var (i, j) = (0, 0);
        while ((i < first.Length) || (j < second.Length))
        {
            while (((i < first.Length) && !char.IsAsciiDigit(first[i])) || ((j < second.Length) && !char.IsAsciiDigit(second[j])))
            {
                var difference = GetOrder(first, i) - GetOrder(second, j);
                if (difference != 0)
                {
                    return difference;
                }

                i++;
                j++;
            }

            var (a, b) = (ReadNumber(first, ref i), ReadNumber(second, ref j));
            var order = a.Length != b.Length ? a.Length.CompareTo(b.Length) : string.CompareOrdinal(a, b);
            if (order != 0)
            {
                return order;
            }
        }

        return 0;
    }

    // "~" is before the end, letters are after it, and everything else is after the letters
    private static int GetOrder(string text, int position) =>
        (position >= text.Length) || char.IsAsciiDigit(text[position]) ? 0
        : text[position] == '~' ? -1
        : char.IsAsciiLetter(text[position]) ? text[position]
        : text[position] + 256;

    // Without the zeros in front, so the longer one is the larger one. It can have more digits than a number type
    private static string ReadNumber(string text, ref int position)
    {
        var start = position;
        while ((position < text.Length) && char.IsAsciiDigit(text[position]))
        {
            position++;
        }

        return text[start..position].TrimStart('0');
    }
}
