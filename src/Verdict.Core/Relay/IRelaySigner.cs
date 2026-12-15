namespace Verdict.Core.Relay;

/// <summary>The instance's relay identity: its Ed25519 public key (the mailbox address) and a signer for relay
/// requests. Backlog #2 supplies the real key.</summary>
public interface IRelaySigner
{
    /// <summary>The 32-byte Ed25519 public key.</summary>
    public byte[] PublicKey { get; }

    /// <summary>The 64-byte Ed25519 signature of <paramref name="data"/>.</summary>
    public byte[] Sign(byte[] data);
}
