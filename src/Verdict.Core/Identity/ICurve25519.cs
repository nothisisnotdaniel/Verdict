namespace Verdict.Core.Identity;

/// <summary>The curve operations Core needs (.NET has no Ed25519 or X25519): Ed25519 for signing, X25519 for
/// sealing. Every key, signature and shared secret is a raw byte array (32 bytes; signatures 64).
/// Verdict.Identity implements it with BouncyCastle.</summary>
public interface ICurve25519
{
    /// <summary>The Ed25519 public key of a 32-byte private key (seed).</summary>
    public byte[] SigningPublicKey(byte[] signingPrivateKey);

    /// <summary>The 64-byte Ed25519 signature of <paramref name="data"/>.</summary>
    public byte[] Sign(byte[] signingPrivateKey, byte[] data);

    /// <summary>True when <paramref name="signature"/> is a valid Ed25519 signature of <paramref name="data"/>
    /// under <paramref name="signingPublicKey"/>; false for any malformed input.</summary>
    public bool Verify(byte[] signingPublicKey, byte[] data, byte[] signature);

    /// <summary>The X25519 public key of a 32-byte private key.</summary>
    public byte[] SealingPublicKey(byte[] sealingPrivateKey);

    /// <summary>The 32-byte X25519 shared secret. Throws <see cref="IdentityException"/> when it is all zero
    /// (a low-order peer key).</summary>
    public byte[] Agree(byte[] sealingPrivateKey, byte[] peerSealingPublicKey);
}
