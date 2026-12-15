using System.Security.Cryptography;

namespace Verdict.Core.Relay;

/// <summary>Nonces for signed relay requests (16 to 64 bytes each, never reused).</summary>
public interface INonceSource
{
    public byte[] Next();
}

/// <summary>32 random bytes per nonce from the system's cryptographic generator.</summary>
public sealed class RandomNonceSource : INonceSource
{
    public byte[] Next()
    {
        return RandomNumberGenerator.GetBytes(32);
    }
}
