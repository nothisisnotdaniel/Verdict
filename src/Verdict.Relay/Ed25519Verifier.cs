using Org.BouncyCastle.Math.EC.Rfc8032;

namespace Verdict.Relay;

/// <summary>The one place that uses BouncyCastle: Ed25519 signature checks (.NET has no Ed25519).</summary>
internal static class Ed25519Verifier
{
    public static bool Verify(byte[] publicKey, byte[] message, byte[] signature)
    {
        if (publicKey.Length != Ed25519.PublicKeySize || signature.Length != Ed25519.SignatureSize)
        {
            return false;
        }

        try
        {
            return Ed25519.Verify(signature, 0, publicKey, 0, message, 0, message.Length);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
