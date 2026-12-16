using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Verdict.Core.Identity;

/// <summary>A short text of a signing key that two people compare out of band (docs/identity.md): the first 9 bytes
/// of SHA-256 over ASCII <c>verdict-fingerprint-v1\n</c> and the 32-byte key, base64url (12 characters), grouped
/// 4-4-4 with U+00B7. 72 bits: enough for an advisory human check, not a key identity.</summary>
public static class Fingerprint
{
    private const string Domain = "verdict-fingerprint-v1\n";

    private const int Bytes = 9;

    private const char Separator = '·';

    public static string Of(ReadOnlySpan<byte> signingKey)
    {
        if (signingKey.Length != PublicIdentity.KeyBytes)
        {
            throw new IdentityException("A public key does not have 32 bytes.");
        }

        byte[] domain = Encoding.ASCII.GetBytes(Domain);
        byte[] input = new byte[domain.Length + signingKey.Length];
        domain.CopyTo(input, 0);
        signingKey.CopyTo(input.AsSpan(domain.Length));
        string text = Base64Url.EncodeToString(SHA256.HashData(input).AsSpan(0, Bytes));
        return string.Join(Separator, text[..4], text[4..8], text[8..]);
    }
}
