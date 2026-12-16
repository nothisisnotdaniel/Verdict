using System.Buffers.Text;

namespace Verdict.Core;

/// <summary>
/// Identifies a participant (asker, decider or consulted person). A plain, non-blank string compared ordinally;
/// for a peer it is <see cref="FromSigningKey"/> of the peer's Ed25519 key.
/// </summary>
public sealed record ParticipantId
{
    public ParticipantId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }

    /// <summary>The id of a peer: the canonical base64url (no padding) of its 32-byte Ed25519 signing key, the same
    /// text as its relay mailbox.</summary>
    public static ParticipantId FromSigningKey(byte[] signingKey)
    {
        ArgumentNullException.ThrowIfNull(signingKey);
        if (signingKey.Length != 32)
        {
            throw new ArgumentException("A signing key has 32 bytes.", nameof(signingKey));
        }

        return new ParticipantId(Base64Url.EncodeToString(signingKey));
    }

    public override string ToString()
    {
        return Value;
    }
}
