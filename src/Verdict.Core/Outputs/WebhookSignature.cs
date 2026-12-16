using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Verdict.Core.Outputs;

/// <summary>
/// The webhook signature: <c>sha256=</c> and the lowercase hex HMAC-SHA256 of <c>"&lt;timestamp&gt;.&lt;body&gt;"</c>
/// (the decimal unix seconds, a '.', then the body bytes as sent) keyed with the secret's UTF-8 bytes. Receivers
/// check it with <c>Verify</c>, and with the overload that takes the current time also refuse a stale delivery.
/// Details: docs/outputs.md.
/// </summary>
public static class WebhookSignature
{
    public const string Prefix = "sha256=";

    /// <summary>A bound that keeps the age subtraction from overflowing.</summary>
    private const long MaxUnixSeconds = 1L << 40;

    /// <summary>The <c>X-Verdict-Signature</c> value.</summary>
    public static string Sign(byte[] secret, long timestamp, byte[] body)
    {
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentNullException.ThrowIfNull(body);
        byte[] prefix = Encoding.ASCII.GetBytes(timestamp.ToString(CultureInfo.InvariantCulture) + ".");
        byte[] signed = new byte[prefix.Length + body.Length];
        prefix.CopyTo(signed, 0);
        body.CopyTo(signed, prefix.Length);
        byte[] mac = HMACSHA256.HashData(secret, signed);
        return Prefix + Convert.ToHexStringLower(mac);
    }

    /// <summary>True when <paramref name="signature"/> is exactly the signature of this timestamp and body with this
    /// secret; compared in constant time.</summary>
    public static bool Verify(byte[] secret, long timestamp, byte[] body, string signature)
    {
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(signature);
        byte[] expected = Encoding.ASCII.GetBytes(Sign(secret, timestamp, body));
        byte[] given = Encoding.UTF8.GetBytes(signature);
        return CryptographicOperations.FixedTimeEquals(expected, given);
    }

    /// <summary><see cref="Verify(byte[], long, byte[], string)"/>, and the timestamp is at most
    /// <paramref name="maxAge"/> away from <paramref name="now"/> (either way), so an old delivery replayed later is
    /// refused.</summary>
    public static bool Verify(
        byte[] secret, long timestamp, byte[] body, string signature, DateTimeOffset now, TimeSpan maxAge)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAge, TimeSpan.Zero);
        long age = Math.Abs(now.ToUnixTimeSeconds() - Math.Clamp(timestamp, -MaxUnixSeconds, MaxUnixSeconds));
        bool fresh = age <= (long)maxAge.TotalSeconds;
        return Verify(secret, timestamp, body, signature) && fresh;
    }
}
