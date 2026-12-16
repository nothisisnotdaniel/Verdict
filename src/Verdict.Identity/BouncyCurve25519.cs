using Org.BouncyCastle.Math.EC.Rfc7748;
using Org.BouncyCastle.Math.EC.Rfc8032;
using Verdict.Core.Identity;

namespace Verdict.Identity;

/// <summary>Ed25519 and X25519 from BouncyCastle (.NET has neither).</summary>
public sealed class BouncyCurve25519 : ICurve25519
{
    public byte[] SigningPublicKey(byte[] signingPrivateKey)
    {
        RequireKey(signingPrivateKey);
        byte[] publicKey = new byte[Ed25519.PublicKeySize];
        Ed25519.GeneratePublicKey(signingPrivateKey, 0, publicKey, 0);
        return publicKey;
    }

    public byte[] Sign(byte[] signingPrivateKey, byte[] data)
    {
        RequireKey(signingPrivateKey);
        ArgumentNullException.ThrowIfNull(data);
        byte[] signature = new byte[Ed25519.SignatureSize];
        Ed25519.Sign(signingPrivateKey, 0, data, 0, data.Length, signature, 0);
        return signature;
    }

    public bool Verify(byte[] signingPublicKey, byte[] data, byte[] signature)
    {
        ArgumentNullException.ThrowIfNull(signingPublicKey);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(signature);
        if (signingPublicKey.Length != Ed25519.PublicKeySize || signature.Length != Ed25519.SignatureSize)
        {
            return false;
        }

        try
        {
            return Ed25519.Verify(signature, 0, signingPublicKey, 0, data, 0, data.Length);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public byte[] SealingPublicKey(byte[] sealingPrivateKey)
    {
        RequireKey(sealingPrivateKey);
        byte[] publicKey = new byte[X25519.PointSize];
        X25519.GeneratePublicKey(sealingPrivateKey, 0, publicKey, 0);
        return publicKey;
    }

    public byte[] Agree(byte[] sealingPrivateKey, byte[] peerSealingPublicKey)
    {
        RequireKey(sealingPrivateKey);
        ArgumentNullException.ThrowIfNull(peerSealingPublicKey);
        if (peerSealingPublicKey.Length != X25519.PointSize)
        {
            throw new IdentityException("A public key does not have 32 bytes.");
        }

        byte[] secret = new byte[X25519.PointSize];
        if (!X25519.CalculateAgreement(sealingPrivateKey, 0, peerSealingPublicKey, 0, secret, 0))
        {
            throw new IdentityException("The shared secret is all zero.");
        }

        return secret;
    }

    private static void RequireKey(byte[] privateKey)
    {
        ArgumentNullException.ThrowIfNull(privateKey);
        if (privateKey.Length != 32)
        {
            throw new ArgumentException("A private key has 32 bytes.", nameof(privateKey));
        }
    }
}
