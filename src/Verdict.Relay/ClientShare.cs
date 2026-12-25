using System.Buffers.Text;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Verdict.Relay;

/// <summary>Turns a client address into the <c>sender</c> value stored with a message: an IPv6 address counts by its
/// /64 prefix, an IPv4 address by itself, and the value is HMAC-SHA256 under a key made at start and held only in
/// memory (base64url, 43 characters). So <c>relay.db</c> and its backups never hold a client address, and a restart
/// makes earlier messages count for no client.</summary>
internal sealed class ClientShare
{
    private readonly byte[] key = RandomNumberGenerator.GetBytes(32);

    /// <summary>The sender value of a client address as given by <see cref="ClientRateLimiter.ClientOf"/>.</summary>
    public string SenderOf(string client)
    {
        byte[] hash = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(PrefixOf(client)));
        return Base64Url.EncodeToString(hash);
    }

    /// <summary>The network value stored with an invite: HMAC-SHA256 of <see cref="NetworkPrefixOf"/> under the same
    /// key (base64url, 43 characters), so the wider invite cap counts without <c>relay.db</c> holding a prefix.</summary>
    public string NetworkOf(string client)
    {
        byte[] hash = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(NetworkPrefixOf(client)));
        return Base64Url.EncodeToString(hash);
    }

    /// <summary>The text that is counted: <c>a.b.c.d</c> for IPv4 (also IPv4-mapped IPv6), <c>prefix::/64</c> for
    /// IPv6, the text itself when it is no address.</summary>
    internal static string PrefixOf(string client)
    {
        if (!IPAddress.TryParse(client, out IPAddress? address))
        {
            return client;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        byte[] bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes).ToString() + "/64";
    }

    /// <summary>The network an invite also counts for: <c>a.b.c.0/24</c> for IPv4 (also IPv4-mapped IPv6, and a
    /// 6to4 address in <c>2002::/16</c> whose IPv4 address in bytes 2 to 5 is global), <c>prefix::/48</c> for other
    /// IPv6 (also a 6to4 address whose embedded IPv4 is in an IANA special-purpose range, such as 10/8 or
    /// 198.51.100/24, so clients behind a misconfigured 6to4 relay do not share one /24), the text itself when it is
    /// no address. Messages and the rate limit do not use it.</summary>
    internal static string NetworkPrefixOf(string client)
    {
        if (!IPAddress.TryParse(client, out IPAddress? address))
        {
            return client;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        byte[] bytes = address.GetAddressBytes();
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            bytes[3] = 0;
            return new IPAddress(bytes).ToString() + "/24";
        }

        if (bytes[0] == 0x20 && bytes[1] == 0x02 && IsGlobalIpv4(bytes.AsSpan(2, 4)))
        {
            return new IPAddress([bytes[2], bytes[3], bytes[4], 0]).ToString() + "/24";
        }

        Array.Clear(bytes, 6, 10);
        return new IPAddress(bytes).ToString() + "/48";
    }

    /// <summary>Whether the IPv4 address in <paramref name="ipv4"/> (4 bytes) is outside every IANA special-purpose
    /// IPv4 range: 0/8, 10/8, 100.64/10, 127/8, 169.254/16, 172.16/12, 192.0.0/24, 192.0.2/24, 192.88.99/24,
    /// 192.168/16, 198.18/15, 198.51.100/24, 203.0.113/24, 224/4 and 240/4.</summary>
    private static bool IsGlobalIpv4(ReadOnlySpan<byte> ipv4)
    {
        byte a = ipv4[0];
        byte b = ipv4[1];
        byte c = ipv4[2];
        bool special = a == 0
            || a == 10
            || (a == 100 && (b & 0xC0) == 64)
            || a == 127
            || (a == 169 && b == 254)
            || (a == 172 && (b & 0xF0) == 16)
            || (a == 192 && b == 0 && c == 0)
            || (a == 192 && b == 0 && c == 2)
            || (a == 192 && b == 88 && c == 99)
            || (a == 192 && b == 168)
            || (a == 198 && (b & 0xFE) == 18)
            || (a == 198 && b == 51 && c == 100)
            || (a == 203 && b == 0 && c == 113)
            || a >= 224;
        return !special;
    }
}
