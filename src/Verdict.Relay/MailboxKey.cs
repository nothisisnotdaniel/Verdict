using System.Buffers.Text;

namespace Verdict.Relay;

/// <summary>A mailbox address: a 32-byte Ed25519 public key in canonical base64url without padding.</summary>
internal static class MailboxKey
{
    public const int KeyBytes = 32;

    /// <summary>Decodes <paramref name="text"/>; false for another length or alphabet, or a non-canonical
    /// form.</summary>
    public static bool TryParse(string? text, out byte[] key)
    {
        key = [];
        if (text is null || text.Length != 43 || !IsBase64Url(text))
        {
            return false;
        }

        byte[] bytes;
        try
        {
            bytes = Base64Url.DecodeFromChars(text);
        }
        catch (FormatException)
        {
            return false;
        }

        if (bytes.Length != KeyBytes || Base64Url.EncodeToString(bytes) != text)
        {
            return false;
        }

        key = bytes;
        return true;
    }

    public static bool IsBase64Url(string text)
    {
        foreach (char c in text)
        {
            bool ok = c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_';
            if (!ok)
            {
                return false;
            }
        }

        return true;
    }
}
