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
}
