using System.Buffers.Text;
using System.Text.Json;
using Verdict.Core.Identity;

namespace Verdict.Core.Messages;

/// <summary>The invitee's answer to an invite code (kind <c>invite-reply</c>, docs/messages.md): UTF-8 JSON
/// <c>{"card","proof"}</c>. <c>card</c> is the invitee's own peer card (at most 512 characters; untrusted text
/// until <see cref="PeerCard.Parse"/> took it), <c>proof</c> is <see cref="InviteCode.ReplyProof"/> over the card's
/// UTF-8 bytes as canonical base64url of 32 bytes. It is the one kind taken from a sender that is not yet a
/// peer.</summary>
public static class InviteReplyMessages
{
    public const string Kind = "invite-reply";

    public const string Error = "The invite reply payload is not valid.";

    /// <summary>The longest card a reply may carry, in characters (a card with a 100-byte name has 249).</summary>
    public const int MaxCardLength = 512;

    /// <summary>The characters of a proof: base64url of 32 bytes without padding.</summary>
    private const int ProofLength = 43;

    public static byte[] Payload(string card, byte[] proof)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(proof);
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("card", card);
            writer.WriteString("proof", Base64Url.EncodeToString(proof));
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>Reads an invite reply payload; any other shape, a card over 512 characters or a proof that is not
    /// canonical base64url of 32 bytes throws <see cref="IdentityException"/> (<see cref="Error"/>). The card is
    /// not parsed here.</summary>
    public static InviteReplyPayload Read(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return StrictJson.Parse(payload, Error, root =>
        {
            StrictJson json = StrictJson.Object(root, Error, "card", "proof");
            string card = json.String("card");
            string proof = json.String("proof");
            if (card.Length > MaxCardLength || proof.Length != ProofLength)
            {
                throw new IdentityException(Error);
            }

            // DecodeFromChars throws FormatException for another alphabet or padding; Parse maps it to Error.
            byte[] bytes = Base64Url.DecodeFromChars(proof);
            bool canonical = string.Equals(Base64Url.EncodeToString(bytes), proof, StringComparison.Ordinal);
            if (bytes.Length != InviteCode.ProofBytes || !canonical)
            {
                throw new IdentityException(Error);
            }

            return new InviteReplyPayload(card, bytes);
        });
    }
}

/// <summary>A read invite reply payload.</summary>
public sealed class InviteReplyPayload
{
    private readonly byte[] proof;

    public InviteReplyPayload(string card, byte[] proof)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(proof);
        Card = card;
        this.proof = proof.ToArray();
    }

    /// <summary>The sender's peer card as sent (untrusted text).</summary>
    public string Card { get; }

    /// <summary>A copy of the 32 proof bytes.</summary>
    public byte[] Proof => proof.ToArray();
}
