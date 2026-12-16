using System.Text;

namespace Verdict.Core.Identity;

/// <summary>A peer's (or the own instance's) public side: a display name (untrusted text, 1 to 100 UTF-8 bytes,
/// stored as given), the 32-byte Ed25519 signing key and the 32-byte X25519 sealing key. Equal when the name
/// (ordinal) and both keys are equal.</summary>
public sealed class PublicIdentity : IEquatable<PublicIdentity>
{
    /// <summary>The longest name, in UTF-8 bytes.</summary>
    public const int MaxNameBytes = 100;

    /// <summary>The size of each public key.</summary>
    public const int KeyBytes = 32;

    private readonly byte[] signingKey;
    private readonly byte[] sealingKey;

    public PublicIdentity(string name, byte[] signingKey, byte[] sealingKey)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(signingKey);
        ArgumentNullException.ThrowIfNull(sealingKey);
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new IdentityException("The name is blank.");
        }

        if (Encoding.UTF8.GetByteCount(name) > MaxNameBytes)
        {
            throw new IdentityException("The name is longer than 100 bytes.");
        }

        if (signingKey.Length != KeyBytes || sealingKey.Length != KeyBytes)
        {
            throw new IdentityException("A public key does not have 32 bytes.");
        }

        Name = name;
        this.signingKey = signingKey.ToArray();
        this.sealingKey = sealingKey.ToArray();
    }

    public string Name { get; }

    /// <summary>A copy of the 32-byte Ed25519 public key.</summary>
    public byte[] SigningKey => signingKey.ToArray();

    /// <summary>A copy of the 32-byte X25519 public key.</summary>
    public byte[] SealingKey => sealingKey.ToArray();

    public bool HasSigningKey(ReadOnlySpan<byte> key)
    {
        return key.SequenceEqual(signingKey);
    }

    public bool HasSealingKey(ReadOnlySpan<byte> key)
    {
        return key.SequenceEqual(sealingKey);
    }

    public bool Equals(PublicIdentity? other)
    {
        return other is not null
            && string.Equals(Name, other.Name, StringComparison.Ordinal)
            && other.HasSigningKey(signingKey)
            && other.HasSealingKey(sealingKey);
    }

    public override bool Equals(object? obj)
    {
        return Equals(obj as PublicIdentity);
    }

    public override int GetHashCode()
    {
        HashCode hash = default;
        hash.AddBytes(signingKey);
        return hash.ToHashCode();
    }
}
