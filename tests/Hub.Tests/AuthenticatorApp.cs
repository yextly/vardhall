using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>Calculates the codes as RFC 6238 says, so the tests do not trust the code that they check.</summary>
internal sealed class AuthenticatorApp(string key, TimeProvider clock)
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <param name="step">0 is the code of now. The host also accepts the ones just before and after it.</param>
    public string GetCode(int step = 0)
    {
        var bits = string.Concat(key.Select(x => Convert.ToString(Alphabet.IndexOf(x, StringComparison.Ordinal), 2).PadLeft(5, '0')));
        var bytes = Enumerable.Range(0, bits.Length / 8).Select(x => Convert.ToByte(bits.Substring(x * 8, 8), 2)).ToArray();
        var counter = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, (clock.GetUtcNow().ToUnixTimeSeconds() / 30) + step);
#pragma warning disable CA5350
        var hash = HMACSHA1.HashData(bytes, counter);
#pragma warning restore CA5350
        var number = BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(hash[^1] & 15)) & int.MaxValue;
        return (number % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    /// <summary>A code that no step near now has.</summary>
    public string GetWrongCode()
    {
        var right = Enumerable.Range(-3, 7).Select(GetCode).ToHashSet();
        return Enumerable.Range(0, 100).Select(x => x.ToString("D6", CultureInfo.InvariantCulture)).First(x => !right.Contains(x));
    }
}
