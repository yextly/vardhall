using System.Net;
using System.Net.Sockets;

namespace Yextly.Vardhall.Hub.SignIn;

/// <summary>Where a request comes from. Behind a proxy that the settings name, it is the address that the proxy saw.</summary>
internal static class ClientAddress
{
    // Whoever has one address of IPv6 has all that start with the same 64 bits
    private const int NetworkBytes = 8;

    public static string? Read(HttpContext context) => Find(context)?.ToString();

    /// <summary>What counts as one client.</summary>
    public static string ReadNetwork(HttpContext context)
    {
        if (Find(context) is not { AddressFamily: AddressFamily.InterNetworkV6 } address)
        {
            return Read(context) ?? "";
        }

        var bytes = address.GetAddressBytes();
        bytes.AsSpan(NetworkBytes).Clear();
        return new IPAddress(bytes).ToString();
    }

    private static IPAddress? Find(HttpContext context) =>
        context.Connection.RemoteIpAddress is { IsIPv4MappedToIPv6: true } address ? address.MapToIPv4() : context.Connection.RemoteIpAddress;
}
