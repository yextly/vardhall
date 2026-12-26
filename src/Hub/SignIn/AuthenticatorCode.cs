using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;

namespace Yextly.Vardhall.Hub.SignIn;

/// <summary>Checks the codes of an authenticator app, as RFC 6238 describes them.</summary>
/// <remarks>Identity can check a code too, but does not say which time step it is from. That is needed to accept each step only once.</remarks>
internal static class AuthenticatorCode
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private const int Digits = 6;
    private const int NumberOfCodes = 1_000_000;
    private const int StepSeconds = 30;

    // As many as Identity accepts, because the clock of a phone is not exact
    private const int StepsAround = 2;

    /// <param name="key">The key of the app.</param>
    /// <param name="text">What the person typed. Apps show the code in two groups, so spaces do not count.</param>
    /// <param name="now">The time of the host.</param>
    /// <param name="lastStep">The step of the last code that was used. Only later ones are accepted.</param>
    /// <returns>The step of the code. Null when the code is wrong.</returns>
    public static long? FindStep(string? key, string? text, DateTimeOffset now, long? lastStep)
    {
        var code = text?.Replace(" ", "", StringComparison.Ordinal);
        if (string.IsNullOrEmpty(key) || (code?.Length != Digits) || !code.All(char.IsAsciiDigit))
        {
            return null;
        }

        var bytes = Decode(key);
        var number = int.Parse(code, NumberStyles.None, CultureInfo.InvariantCulture);
        var current = now.ToUnixTimeSeconds() / StepSeconds;
        for (var step = current - StepsAround; step <= current + StepsAround; step++)
        {
            if ((lastStep == null || step > lastStep) && (Calculate(bytes, step) == number))
            {
                return step;
            }
        }

        return null;
    }

    private static int Calculate(byte[] key, long step)
    {
        Span<byte> counter = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        Span<byte> hash = stackalloc byte[HMACSHA1.HashSizeInBytes];
#pragma warning disable CA5350 // The apps know only this one
        HMACSHA1.HashData(key, counter, hash);
#pragma warning restore CA5350
        return (BinaryPrimitives.ReadInt32BigEndian(hash[(hash[^1] & 15)..]) & int.MaxValue) % NumberOfCodes;
    }

    private static byte[] Decode(string key)
    {
        var result = new byte[key.Length * 5 / 8];
        var (buffer, bits, index) = (0, 0, 0);
        foreach (var character in key)
        {
            var value = Alphabet.IndexOf(character, StringComparison.Ordinal);
            if (value < 0)
            {
                throw new FormatException("The key of an authenticator app is not in Base32.");
            }

            buffer = ((buffer << 5) | value) & 0xFFF;
            bits += 5;
            if (bits >= 8)
            {
                bits -= 8;
                result[index++] = (byte)(buffer >> bits);
            }
        }

        return result;
    }
}
