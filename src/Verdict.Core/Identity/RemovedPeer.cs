using System.Text;

namespace Verdict.Core.Identity;

/// <summary>A peer the user removed (docs/identity.md): its 32-byte Ed25519 signing key and its last name (untrusted
/// peer text, as <see cref="PublicIdentity.Name"/>). It has no sealing key and is for display only: nothing is ever
/// opened or sealed with it.</summary>
public sealed class RemovedPeer
{
    private readonly byte[] signingKey;

    public RemovedPeer(byte[] signingKey, string name)
    {
        ArgumentNullException.ThrowIfNull(signingKey);
        ArgumentNullException.ThrowIfNull(name);
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new IdentityException("The name is blank.");
        }

        if (Encoding.UTF8.GetByteCount(name) > PublicIdentity.MaxNameBytes)
        {
            throw new IdentityException("The name is longer than 100 bytes.");
        }

        if (signingKey.Length != PublicIdentity.KeyBytes)
        {
            throw new IdentityException("A public key does not have 32 bytes.");
        }

        this.signingKey = signingKey.ToArray();
        Name = name;
    }

    /// <summary>A copy of the 32-byte Ed25519 public key.</summary>
    public byte[] SigningKey => signingKey.ToArray();

    public string Name { get; }

    public bool HasSigningKey(ReadOnlySpan<byte> key)
    {
        return key.SequenceEqual(signingKey);
    }
}
