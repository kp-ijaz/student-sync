using System.Net;
using System.Net.Sockets;

namespace StudentSync.Contracts;

/// <summary>
/// The name a visitor's address goes by in limits and counters. An IPv4 address is one visitor. An IPv6 connection
/// comes with a whole block of addresses (a /64, millions of millions) for one home or phone, so the block is the
/// visitor: otherwise one person could be a new visitor with every request.
/// </summary>
public static class VisitorKey
{
    public const string Unknown = "unknown";

    public static string Of(IPAddress? address)
    {
        if (address is null) return Unknown;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6) return address.ToString();
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }

    /// <summary>The same for an address that arrives as text; anything that is not an address is one shared "unknown".</summary>
    public static string Of(string? address) =>
        address is { Length: > 0 and <= 64 } && IPAddress.TryParse(address, out var parsed) ? Of(parsed) : Unknown;
}
