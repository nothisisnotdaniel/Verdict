using System.Security.Cryptography;
using System.Text;
using Verdict.Core.Identity;
using Verdict.Identity;

namespace Verdict.Core.Tests.Identity;

/// <summary>Job 749 AC-3: <see cref="Envelope.OpenUnknown"/> opens a blob from a sender in no peer book with every
/// check of <see cref="Envelope.Open"/> except the book, and verifies the signature under the key the message
/// carries.</summary>
public sealed class EnvelopeUnknownTests
{
    private const string Kind = "test-kind";

    private static readonly byte[] Payload = Encoding.UTF8.GetBytes("payload from a stranger");

    private readonly InstanceKeys ann = Instances.Keys(1);
    private readonly InstanceKeys bob = Instances.Keys(2);
    private readonly InstanceKeys cid = Instances.Keys(3);

    [Fact]
    public void OpenUnknown_ReturnsTheSenderKeyTheKindAndThePayload_AndOpenStillRefusesTheBlob()
    {
        byte[] blob = Seal(ann, bob);

        UnknownSenderMessage opened = Instances.Envelope.OpenUnknown(bob, blob);
        IdentityException refused = Assert.Throws<IdentityException>(
            () => Instances.Envelope.Open(bob, Instances.Book(bob, cid), blob));

        Assert.Equal(ann.SigningKey, opened.SenderKey);
        Assert.Equal(Kind, opened.Kind);
        Assert.Equal(Payload, opened.Payload);
        Assert.Equal("The message is signed by an unknown key.", refused.Message);
    }

    // The result hands out copies: a caller cannot change what the next reader gets.
    [Fact]
    public void OpenUnknown_GivesCopies()
    {
        UnknownSenderMessage opened = Instances.Envelope.OpenUnknown(bob, Seal(ann, bob));

        opened.SenderKey[0] ^= 1;
        opened.Payload[0] ^= 1;

        Assert.Equal(ann.SigningKey, opened.SenderKey);
        Assert.Equal(Payload, opened.Payload);
    }

    [Fact]
    public void OpenUnknown_ASignatureByAnotherKey_IsAMismatchedKey()
    {
        InstanceKeys mallory = Instances.Keys(9);
        byte[] blob = Seal(new LyingKeys(ann, mallory), bob);

        IdentityException error = Assert.Throws<IdentityException>(() => Instances.Envelope.OpenUnknown(bob, blob));

        Assert.Equal("The message signature does not match the sender's key.", error.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(44)]
    [InlineData(60)]
    public void OpenUnknown_AShortBlob_IsRefused(int length)
    {
        byte[] blob = Seal(ann, bob)[..length];

        Refused("The message is shorter than its header.", bob, blob);
    }

    [Theory]
    [InlineData(0x00)]
    [InlineData(0x02)]
    [InlineData(0xFF)]
    public void OpenUnknown_AnUnknownVersion_IsRefused(byte version)
    {
        byte[] blob = Seal(ann, bob);
        blob[0] = version;

        Refused("The message has an unknown version.", bob, blob);
    }

    [Fact]
    public void OpenUnknown_AnOversizedBlob_IsRefused()
    {
        byte[] blob = new byte[Envelope.MaxBlobBytes + 1];
        blob[0] = Envelope.Version;

        Refused("The message is too large.", bob, blob);
    }

    [Fact]
    public void OpenUnknown_AnyFlippedByte_IsRefused()
    {
        byte[] blob = Seal(ann, bob);

        for (int i = 0; i < blob.Length; i++)
        {
            byte[] flipped = blob.ToArray();
            flipped[i] ^= 0x01;
            Assert.Throws<IdentityException>(() => Instances.Envelope.OpenUnknown(bob, flipped));
        }

        byte[] tampered = blob.ToArray();
        tampered[^1] ^= 0x80;
        Refused("The message could not be opened.", bob, tampered);
        Assert.Throws<IdentityException>(() => Instances.Envelope.OpenUnknown(cid, blob));
    }

    // A sealed plaintext that is no signed message: the same fixed text as Open gives.
    [Theory]
    [InlineData(0)]
    [InlineData(40)]
    [InlineData(200)]
    public void OpenUnknown_AMalformedMessage_IsRefused(int plainLength)
    {
        byte[] malformed = SealRaw(bob, new byte[plainLength]);

        Refused("The message is malformed.", bob, malformed);
        IdentityException known = Assert.Throws<IdentityException>(
            () => Instances.Envelope.Open(bob, Instances.Book(bob, ann), malformed));
        Assert.Equal("The message is malformed.", known.Message);
    }

    [Fact]
    public void OpenUnknown_AMessageAddressedToAnotherInstance_IsRefused()
    {
        PublicIdentity forwarded = new("cid", bob.SigningKey, cid.SealingKey);
        byte[] blob = Instances.Envelope.Seal(ann, forwarded, Kind, Payload, new FixedRandomSource(50));

        Refused("The message is addressed to another instance.", cid, blob);
    }

    private static void Refused(string expected, InstanceKeys recipient, byte[] blob)
    {
        IdentityException error = Assert.Throws<IdentityException>(
            () => Instances.Envelope.OpenUnknown(recipient, blob));

        Assert.Equal(expected, error.Message);
    }

    private static byte[] Seal(IIdentityKeys sender, InstanceKeys recipient)
    {
        return Instances.Envelope.Seal(
            sender, recipient.Identity("recipient"), Kind, Payload, new FixedRandomSource(50));
    }

    /// <summary>Seals <paramref name="plain"/> to <paramref name="recipient"/> as <see cref="Envelope.Seal"/> does,
    /// without the signed message inside.</summary>
    private static byte[] SealRaw(InstanceKeys recipient, byte[] plain)
    {
        FixedRandomSource random = new(60);
        byte[] ephemeralPrivate = random.GetBytes(32);
        byte[] nonce = random.GetBytes(12);
        byte[] ephemeralPublic = Instances.Curve.SealingPublicKey(ephemeralPrivate);
        byte[] key = HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            Instances.Curve.Agree(ephemeralPrivate, recipient.SealingKey),
            32,
            [.. ephemeralPublic, .. recipient.SealingKey],
            Encoding.ASCII.GetBytes("verdict-seal-v1"));
        byte[] blob = new byte[45 + plain.Length + 16];
        blob[0] = Envelope.Version;
        ephemeralPublic.CopyTo(blob, 1);
        nonce.CopyTo(blob, 33);
        using AesGcm aes = new(key, 16);
        aes.Encrypt(nonce, plain, blob.AsSpan(45, plain.Length), blob.AsSpan(45 + plain.Length), blob.AsSpan(0, 45));
        return blob;
    }
}
