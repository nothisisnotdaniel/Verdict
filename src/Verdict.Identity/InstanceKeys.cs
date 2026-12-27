using System.Buffers.Text;
using Verdict.Core.Identity;
using Verdict.Core.Relay;

namespace Verdict.Identity;

/// <summary>The instance's own Ed25519 signing key and X25519 sealing key. The private keys never leave this
/// object (no property, no <see cref="ToString"/>); it signs relay requests and messages, and agrees shared
/// secrets for sealing.</summary>
public sealed class InstanceKeys : IIdentityKeys, IRelaySigner
{
    /// <summary>The size of each private key.</summary>
    public const int PrivateKeyBytes = 32;

    private readonly ICurve25519 curve;
    private readonly byte[] signingPrivate;
    private readonly byte[] sealingPrivate;
    private readonly byte[] signingPublic;
    private readonly byte[] sealingPublic;

    internal InstanceKeys(ICurve25519 curve, byte[] signingPrivate, byte[] sealingPrivate)
    {
        this.curve = curve;
        this.signingPrivate = signingPrivate.ToArray();
        this.sealingPrivate = sealingPrivate.ToArray();
        signingPublic = curve.SigningPublicKey(this.signingPrivate);
        sealingPublic = curve.SealingPublicKey(this.sealingPrivate);
    }

    public byte[] SigningKey => signingPublic.ToArray();

    public byte[] SealingKey => sealingPublic.ToArray();

    /// <summary>The signing key, as <see cref="IRelaySigner"/> names it (the relay mailbox address).</summary>
    public byte[] PublicKey => signingPublic.ToArray();

    /// <summary>New keys from <paramref name="random"/>, held in memory only (<see cref="KeyStore"/> keeps them on
    /// disk).</summary>
    public static InstanceKeys Generate(ICurve25519 curve, IRandomSource random)
    {
        ArgumentNullException.ThrowIfNull(curve);
        ArgumentNullException.ThrowIfNull(random);
        return new InstanceKeys(curve, random.GetBytes(PrivateKeyBytes), random.GetBytes(PrivateKeyBytes));
    }

    /// <summary>The public identity under <paramref name="name"/>, for the own peer card and peer book.</summary>
    public PublicIdentity Identity(string name)
    {
        return new PublicIdentity(name, signingPublic, sealingPublic);
    }

    public byte[] Sign(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return curve.Sign(signingPrivate, data);
    }

    public byte[] Agree(byte[] peerSealingKey)
    {
        ArgumentNullException.ThrowIfNull(peerSealingKey);
        return curve.Agree(sealingPrivate, peerSealingKey);
    }

    /// <summary>Names only the public signing key (base64url), never a private key.</summary>
    public override string ToString()
    {
        return "InstanceKeys(" + Base64Url.EncodeToString(signingPublic) + ")";
    }
}
