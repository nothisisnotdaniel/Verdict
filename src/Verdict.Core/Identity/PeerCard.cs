using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Verdict.Core.Identity;

/// <summary>The one-line text a user pastes to add a peer (docs/identity.md):
/// <c>verdict-peer-v1.&lt;name&gt;.&lt;signKey&gt;.&lt;sealKey&gt;.&lt;check&gt;</c>, every part base64url without
/// padding; check is the first 4 bytes of SHA-256 over the text before the last dot.</summary>
public static class PeerCard
{
    public const string Prefix = "verdict-peer-v1";

    /// <summary>Longer than any valid card (a 100-byte name gives 249 characters).</summary>
    private const int MaxLength = 512;

    private const int CheckBytes = 4;

    public static string Format(PublicIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        string body = Prefix
            + "." + Base64Url.EncodeToString(Encoding.UTF8.GetBytes(identity.Name))
            + "." + Base64Url.EncodeToString(identity.SigningKey)
            + "." + Base64Url.EncodeToString(identity.SealingKey);
        return body + "." + Base64Url.EncodeToString(Check(body));
    }

    /// <summary>Reads a card (outer white space is ignored); throws <see cref="IdentityException"/> when any part is
    /// wrong.</summary>
    public static PublicIdentity Parse(string card)
    {
        ArgumentNullException.ThrowIfNull(card);
        string text = card.Trim();
        if (text.Length > MaxLength)
        {
            throw new IdentityException("The peer card is too long.");
        }

        string[] parts = text.Split('.');
        if (parts.Length != 5)
        {
            throw new IdentityException("The peer card does not have five parts.");
        }

        if (!string.Equals(parts[0], Prefix, StringComparison.Ordinal))
        {
            throw new IdentityException("The peer card does not start with verdict-peer-v1.");
        }

        byte[] nameBytes = Decode(parts[1]);
        byte[] signingKey = Decode(parts[2]);
        byte[] sealingKey = Decode(parts[3]);
        byte[] check = Decode(parts[4]);
        string body = text[..text.LastIndexOf('.')];
        if (check.Length != CheckBytes || !CryptographicOperations.FixedTimeEquals(check, Check(body)))
        {
            throw new IdentityException("The peer card check does not match.");
        }

        if (signingKey.Length != PublicIdentity.KeyBytes || sealingKey.Length != PublicIdentity.KeyBytes)
        {
            throw new IdentityException("A public key does not have 32 bytes.");
        }

        if (nameBytes.Length > PublicIdentity.MaxNameBytes)
        {
            throw new IdentityException("The name is longer than 100 bytes.");
        }

        string name;
        try
        {
            name = new UTF8Encoding(false, true).GetString(nameBytes);
        }
        catch (DecoderFallbackException)
        {
            throw new IdentityException("The name is not valid UTF-8.");
        }

        return new PublicIdentity(name, signingKey, sealingKey);
    }

    private static byte[] Check(string body)
    {
        return SHA256.HashData(Encoding.ASCII.GetBytes(body))[..CheckBytes];
    }

    private static byte[] Decode(string part)
    {
        foreach (char c in part)
        {
            bool ok = c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_';
            if (!ok)
            {
                throw new IdentityException("A peer card part is not base64url.");
            }
        }

        byte[] bytes;
        try
        {
            bytes = Base64Url.DecodeFromChars(part);
        }
        catch (FormatException)
        {
            throw new IdentityException("A peer card part is not base64url.");
        }

        if (!string.Equals(Base64Url.EncodeToString(bytes), part, StringComparison.Ordinal))
        {
            throw new IdentityException("A peer card part is not base64url.");
        }

        return bytes;
    }
}
