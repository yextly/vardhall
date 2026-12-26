using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Yextly.Vardhall.Web.SignIn;

/// <summary>Random and long, so a fast hash without a salt is enough to store it.</summary>
internal static class SecretToken
{
    private const int Bytes = 32;

    /// <summary>The length of every token, without a prefix.</summary>
    private const int Length = 43;

    public static string Create() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(Bytes));

    /// <returns>Null when it cannot be a token, so the database is not asked.</returns>
    public static byte[]? Hash(string? token) =>
        (token?.Length == Length) && token.All(char.IsAscii) ? SHA256.HashData(Encoding.ASCII.GetBytes(token)) : null;
}
