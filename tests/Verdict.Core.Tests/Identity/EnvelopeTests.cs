using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Verdict.Core.Identity;
using Verdict.Identity;

namespace Verdict.Core.Tests.Identity;

/// <summary>AC-7..AC-9: sealing and opening, the blob bytes, and every refusal.</summary>
public sealed class EnvelopeTests
{
    private const string Kind = "test-kind";

    private static readonly byte[] Payload = Encoding.UTF8.GetBytes("payload: the secret question, distinct text");

    private readonly InstanceKeys ann = Instances.Keys(1);
    private readonly InstanceKeys bob = Instances.Keys(2);
    private readonly InstanceKeys cid = Instances.Keys(3);

    [Fact]
    public void OpenByTheRecipientReturnsTheSenderFromTheBookTheKindAndThePayload()
    {
        PeerBook bobsBook = Instances.Book(bob, cid, ann);
        byte[] blob = Seal(ann, bob, new FixedRandomSource(50));

        OpenedMessage opened = Instances.Envelope.Open(bob, bobsBook, blob);

        Assert.Same(bobsBook.Peers[1], opened.Sender);
        Assert.Equal(ann.Identity("peer-2"), opened.Sender);
        Assert.Equal(Kind, opened.Kind);
        Assert.Equal(Payload, opened.Payload);
    }

    [Fact]
    public void BlobBytesAreVersionEphemeralKeyNonceCiphertextAndTagOverTheSignedMessage()
    {
        byte[] blob = Seal(ann, bob, new FixedRandomSource(50));

        FixedRandomSource replay = new(50);
        byte[] ephemeralPrivate = replay.GetBytes(32);
        byte[] nonce = replay.GetBytes(12);
        byte[] ephemeralPublic = Instances.Curve.SealingPublicKey(ephemeralPrivate);
        Assert.Equal(0x01, blob[0]);
        Assert.Equal(ephemeralPublic, blob[1..33]);
        Assert.Equal(nonce, blob[33..45]);
        byte[] secret = Instances.Curve.Agree(ephemeralPrivate, bob.SealingKey);
        byte[] key = HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            secret,
            32,
            [.. ephemeralPublic, .. bob.SealingKey],
            Encoding.ASCII.GetBytes("verdict-seal-v1"));
        byte[] plain = new byte[blob.Length - 45 - 16];
        using (AesGcm aes = new(key, 16))
        {
            aes.Decrypt(nonce, blob.AsSpan(45, plain.Length), blob.AsSpan(blob.Length - 16), plain, blob.AsSpan(0, 45));
        }

        Assert.Equal(0x01, plain[0]);
        Assert.Equal(ann.SigningKey, plain[1..33]);
        Assert.Equal(bob.SigningKey, plain[33..65]);
        Assert.Equal(Kind.Length, plain[65]);
        Assert.Equal(Kind, Encoding.ASCII.GetString(plain, 66, Kind.Length));
        int lengthAt = 66 + Kind.Length;
        Assert.Equal(Payload.Length, BinaryPrimitives.ReadInt32BigEndian(plain.AsSpan(lengthAt, 4)));
        int bodyLength = lengthAt + 4 + Payload.Length;
        Assert.Equal(Payload, plain[(lengthAt + 4)..bodyLength]);
        Assert.Equal(bodyLength + 64, plain.Length);
        byte[] signed = [.. Encoding.ASCII.GetBytes("verdict-sign-v1\n"), .. plain[..bodyLength]];
        Assert.True(Instances.Curve.Verify(ann.SigningKey, signed, plain[bodyLength..]));
    }

    [Fact]
    public void FixedRandomGivesTheSameBlobAndRealRandomAFreshEphemeralKeyAndNonceEachTime()
    {
        byte[] first = Seal(ann, bob, new FixedRandomSource(50));
        byte[] again = Seal(ann, bob, new FixedRandomSource(50));
        SystemRandomSource random = new();
        byte[] real1 = Seal(ann, bob, random);
        byte[] real2 = Seal(ann, bob, random);

        Assert.Equal(first, again);
        Assert.NotEqual(real1[1..33], real2[1..33]);
        Assert.NotEqual(real1[33..45], real2[33..45]);
        PeerBook bobsBook = Instances.Book(bob, ann);
        Assert.Equal(Payload, Instances.Envelope.Open(bob, bobsBook, real1).Payload);
        Assert.Equal(Payload, Instances.Envelope.Open(bob, bobsBook, real2).Payload);
    }

    [Fact]
    public void BlobHoldsNeitherThePayloadNorTheKindInPlainForm()
    {
        byte[] blob = Seal(ann, bob, new FixedRandomSource(50));

        Assert.Equal(-1, blob.AsSpan().IndexOf(Payload));
        Assert.Equal(-1, blob.AsSpan().IndexOf(Encoding.ASCII.GetBytes(Kind)));
        Assert.Equal(-1, blob.AsSpan().IndexOf(Payload.AsSpan(0, 8)));
    }

    [Fact]
    public void AnyOtherInstanceCannotOpenTheBlob()
    {
        byte[] blob = Seal(ann, bob, new FixedRandomSource(50));

        Assert.Throws<IdentityException>(() => Instances.Envelope.Open(cid, Instances.Book(cid, ann, bob), blob));
        Assert.Throws<IdentityException>(() => Instances.Envelope.Open(ann, Instances.Book(ann, bob), blob));
    }

    [Fact]
    public void FlippingAnySingleByteOfTheBlobIsRefused()
    {
        byte[] blob = Seal(ann, bob, new FixedRandomSource(50));
        PeerBook bobsBook = Instances.Book(bob, ann);

        for (int i = 0; i < blob.Length; i++)
        {
            foreach (byte mask in new byte[] { 0x01, 0x80, 0xFF })
            {
                byte[] flipped = blob.ToArray();
                flipped[i] ^= mask;
                Assert.Throws<IdentityException>(() => Instances.Envelope.Open(bob, bobsBook, flipped));
            }
        }

        Assert.Equal(Payload, Instances.Envelope.Open(bob, bobsBook, blob).Payload);
    }

    [Fact]
    public void SenderNotInTheBookIsAnUnknownKey()
    {
        byte[] blob = Seal(ann, bob, new FixedRandomSource(50));

        IdentityException error = Assert.Throws<IdentityException>(
            () => Instances.Envelope.Open(bob, Instances.Book(bob, cid), blob));

        Assert.Equal("The message is signed by an unknown key.", error.Message);
    }

    [Fact]
    public void SignatureByAnotherKeyIsAMismatchedKey()
    {
        InstanceKeys mallory = Instances.Keys(9);
        byte[] blob = Seal(new LyingKeys(ann, mallory), bob, new FixedRandomSource(50));

        IdentityException error = Assert.Throws<IdentityException>(
            () => Instances.Envelope.Open(bob, Instances.Book(bob, ann, mallory), blob));

        Assert.Equal("The message signature does not match the sender's key.", error.Message);
    }

    [Fact]
    public void MessageAddressedToAnotherRecipientButSealedToThisOneIsRefused()
    {
        PublicIdentity forwarded = new("cid", bob.SigningKey, cid.SealingKey);
        byte[] blob = Instances.Envelope.Seal(ann, forwarded, Kind, Payload, new FixedRandomSource(50));

        IdentityException error = Assert.Throws<IdentityException>(
            () => Instances.Envelope.Open(cid, Instances.Book(cid, ann, bob), blob));

        Assert.Equal("The message is addressed to another instance.", error.Message);
    }

    [Fact]
    public void AllZeroSharedSecretIsRefused()
    {
        byte[] blob = Seal(ann, bob, new FixedRandomSource(50));
        byte[] lowOrder = blob.ToArray();
        Array.Clear(lowOrder, 1, 32);

        IdentityException curveError = Assert.Throws<IdentityException>(
            () => Instances.Envelope.Open(bob, Instances.Book(bob, ann), lowOrder));
        IdentityException coreError = Assert.Throws<IdentityException>(
            () => Instances.Envelope.Open(new LyingKeys(bob, bob, zeroSecret: true), Instances.Book(bob, ann), blob));

        Assert.Equal("The shared secret is all zero.", curveError.Message);
        Assert.Equal("The shared secret is all zero.", coreError.Message);
    }

    [Theory]
    [InlineData(0x00)]
    [InlineData(0x02)]
    [InlineData(0xFF)]
    public void UnknownVersionByteIsRefused(byte version)
    {
        byte[] blob = Seal(ann, bob, new FixedRandomSource(50));
        blob[0] = version;

        IdentityException error = Assert.Throws<IdentityException>(
            () => Instances.Envelope.Open(bob, Instances.Book(bob, ann), blob));

        Assert.Equal("The message has an unknown version.", error.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(44)]
    [InlineData(60)]
    public void BlobShorterThanTheHeaderIsRefused(int length)
    {
        byte[] blob = Seal(ann, bob, new FixedRandomSource(50))[..length];

        IdentityException error = Assert.Throws<IdentityException>(
            () => Instances.Envelope.Open(bob, Instances.Book(bob, ann), blob));

        Assert.Equal("The message is shorter than its header.", error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Verdict")]
    [InlineData("a b")]
    [InlineData("kind-that-is-longer-than-32-chars")]
    public void SealRefusesAKindOutsideTheAllowedCharacters(string kind)
    {
        Assert.Throws<IdentityException>(
            () => Instances.Envelope.Seal(ann, bob.Identity("bob"), kind, Payload, new FixedRandomSource(50)));
    }

    private static byte[] Seal(IIdentityKeys sender, InstanceKeys recipient, IRandomSource random)
    {
        return Instances.Envelope.Seal(sender, recipient.Identity("recipient"), Kind, Payload, random);
    }
}
