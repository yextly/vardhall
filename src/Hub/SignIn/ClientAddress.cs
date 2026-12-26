using System.Net;
using System.Net.Sockets;

namespace Yextly.Vardhall.Hub.SignIn;

/// <summary>Where a request comes from. Behind a proxy that the settings name, it is the address that the proxy saw.</summary>
internal static class ClientAddress
{
    // Whoever has one address of IPv6 has all that start with the same 64 bits
    private const int NetworkBytes = 8;

    // Many customers get a block of such networks, of this size at most
    private const int SiteBytes = 6;

    public static string? Read(HttpContext context) => Find(context)?.ToString();

    /// <summary>What counts as one client.</summary>
    public static string ReadNetwork(HttpContext context) => ReadNetwork(context, NetworkBytes);

    /// <summary>The 48 bits that all networks of one customer can have in common. Null for an address of IPv4.</summary>
    public static string? ReadSite(HttpContext context) => Find(context)?.AddressFamily == AddressFamily.InterNetworkV6 ? ReadNetwork(context, SiteBytes) : null;

    private static string ReadNetwork(HttpContext context, int size)
    {
        if (Find(context) is not { AddressFamily: AddressFamily.InterNetworkV6 } address)
        {
            return Read(context) ?? "";
        }

        var bytes = address.GetAddressBytes();
        bytes.AsSpan(size).Clear();
        return new IPAddress(bytes).ToString();
    }

    private static IPAddress? Find(HttpContext context) =>
        context.Connection.RemoteIpAddress is { IsIPv4MappedToIPv6: true } address ? address.MapToIPv4() : context.Connection.RemoteIpAddress;
}
