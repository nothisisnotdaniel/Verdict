using System.Security.Cryptography;

namespace Verdict.Core.Identity;

/// <summary>Random bytes of any length for keys, ephemeral keys and nonces. Tests pass a fixed fake.</summary>
public interface IRandomSource
{
    public byte[] GetBytes(int count);
}

/// <summary>Random bytes from the system's cryptographic generator.</summary>
public sealed class SystemRandomSource : IRandomSource
{
    public byte[] GetBytes(int count)
    {
        return RandomNumberGenerator.GetBytes(count);
    }
}
