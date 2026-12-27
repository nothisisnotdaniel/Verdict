namespace Verdict.Core.Identity;

/// <summary>A message that <see cref="Envelope.Open"/> decrypted and verified: the sender from the peer book, the
/// kind and the payload. Only <see cref="Envelope"/> creates it, so holding one means the checks passed.</summary>
public sealed class OpenedMessage
{
    private readonly byte[] payload;

    internal OpenedMessage(PublicIdentity sender, string kind, byte[] payload)
    {
        Sender = sender;
        Kind = kind;
        this.payload = payload;
    }

    public PublicIdentity Sender { get; }

    public string Kind { get; }

    /// <summary>A copy of the payload bytes (untrusted content from the sender).</summary>
    public byte[] Payload => payload.ToArray();
}
