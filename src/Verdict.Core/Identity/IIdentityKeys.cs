namespace Verdict.Core.Identity;

/// <summary>An instance's own key pair for signing (Ed25519) and sealing (X25519). The private keys stay inside the
/// implementation: callers only get the public keys, signatures and shared secrets.</summary>
public interface IIdentityKeys
{
    /// <summary>The 32-byte Ed25519 public key.</summary>
    public byte[] SigningKey { get; }

    /// <summary>The 32-byte X25519 public key.</summary>
    public byte[] SealingKey { get; }

    /// <summary>The 64-byte Ed25519 signature of <paramref name="data"/>.</summary>
    public byte[] Sign(byte[] data);

    /// <summary>The 32-byte X25519 shared secret with a peer's sealing key; throws <see cref="IdentityException"/>
    /// when it is all zero.</summary>
    public byte[] Agree(byte[] peerSealingKey);
}
