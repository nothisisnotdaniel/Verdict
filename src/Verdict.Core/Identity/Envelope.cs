using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Verdict.Core.Identity;

/// <summary>Signs and seals one message to one recipient, and opens and verifies what arrives (docs/identity.md).
/// Blob: <c>0x01 | ephemeral X25519 public key (32) | nonce (12) | ciphertext | tag (16)</c>, sealed with AES-256-GCM
/// under HKDF-SHA256(X25519(ephemeral, recipient), salt = ephemeral key + recipient sealing key,
/// info = "verdict-seal-v1"). The plaintext is the signed message
/// <c>0x01 | sender signing key (32) | recipient signing key (32) | kind length (1) | kind | payload length (4, big
/// endian) | payload | Ed25519 signature (64)</c>; the signature covers "verdict-sign-v1\n" and every byte before
/// it.</summary>
public sealed class Envelope
{
    public const byte Version = 0x01;

    public const int KeyBytes = 32;

    public const int NonceBytes = 12;

    public const int TagBytes = 16;

    /// <summary>Version byte, ephemeral public key and nonce.</summary>
    public const int HeaderBytes = 1 + KeyBytes + NonceBytes;

    public const int MaxKindLength = 32;

    /// <summary>The largest blob (the relay's limit).</summary>
    public const int MaxBlobBytes = 65536;

    private const int SignatureBytes = 64;

    private static readonly byte[] SealInfo = Encoding.ASCII.GetBytes("verdict-seal-v1");

    private static readonly byte[] SignContext = Encoding.ASCII.GetBytes("verdict-sign-v1\n");

    private readonly ICurve25519 curve;

    public Envelope(ICurve25519 curve)
    {
        ArgumentNullException.ThrowIfNull(curve);
        this.curve = curve;
    }

    /// <summary>Signs the message with the sender's key, addressed to the recipient's signing key, and seals it to
    /// the recipient's sealing key with a fresh ephemeral key and nonce from <paramref name="random"/>.</summary>
    public byte[] Seal(
        IIdentityKeys sender, PublicIdentity recipient, string kind, byte[] payload, IRandomSource random)
    {
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(recipient);
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(random);
        if (!IsKind(kind))
        {
            throw new IdentityException("The kind is not 1 to 32 characters of a-z, 0-9 and '-'.");
        }

        byte[] senderKey = sender.SigningKey;
        if (senderKey.Length != KeyBytes)
        {
            throw new ArgumentException("The sender's signing key does not have 32 bytes.", nameof(sender));
        }

        // The payload.Length check keeps the sum below from overflowing int for a payload near int.MaxValue.
        int bodyLength = 1 + KeyBytes + KeyBytes + 1 + kind.Length + 4 + payload.Length;
        if (payload.Length > MaxBlobBytes || HeaderBytes + bodyLength + SignatureBytes + TagBytes > MaxBlobBytes)
        {
            throw new IdentityException("The payload is too large.");
        }

        byte[] plain = new byte[bodyLength + SignatureBytes];
        Span<byte> at = plain;
        at[0] = Version;
        senderKey.CopyTo(at[1..]);
        recipient.SigningKey.CopyTo(at[(1 + KeyBytes)..]);
        int offset = 1 + KeyBytes + KeyBytes;
        at[offset] = (byte)kind.Length;
        Encoding.ASCII.GetBytes(kind).CopyTo(at[(offset + 1)..]);
        offset += 1 + kind.Length;
        BinaryPrimitives.WriteInt32BigEndian(at[offset..], payload.Length);
        payload.CopyTo(at[(offset + 4)..]);
        byte[] signature = sender.Sign(SignedBytes(plain.AsSpan(0, bodyLength)));
        signature.CopyTo(at[bodyLength..]);

        byte[] ephemeralPrivate = random.GetBytes(KeyBytes);
        byte[] nonce = random.GetBytes(NonceBytes);
        byte[] ephemeralPublic = curve.SealingPublicKey(ephemeralPrivate);
        byte[] secret = curve.Agree(ephemeralPrivate, recipient.SealingKey);
        CryptographicOperations.ZeroMemory(ephemeralPrivate);
        byte[] blob = new byte[HeaderBytes + plain.Length + TagBytes];
        blob[0] = Version;
        ephemeralPublic.CopyTo(blob, 1);
        nonce.CopyTo(blob, 1 + KeyBytes);
        byte[] key = DeriveKey(secret, ephemeralPublic, recipient.SealingKey);
        try
        {
            using AesGcm aes = new(key, TagBytes);
            aes.Encrypt(
                nonce,
                plain,
                blob.AsSpan(HeaderBytes, plain.Length),
                blob.AsSpan(HeaderBytes + plain.Length, TagBytes),
                blob.AsSpan(0, HeaderBytes));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }

        return blob;
    }

    /// <summary>Opens a blob sealed to <paramref name="recipient"/> and verifies it. Throws
    /// <see cref="IdentityException"/> for a short or unknown blob, one that does not decrypt, one addressed to
    /// another instance, a sender not in <paramref name="peers"/> or a signature that does not verify.</summary>
    public OpenedMessage Open(IIdentityKeys recipient, PeerBook peers, byte[] blob)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        ArgumentNullException.ThrowIfNull(peers);
        ArgumentNullException.ThrowIfNull(blob);
        SignedMessage message = Read(recipient, Decrypt(recipient, blob));
        PublicIdentity? sender = peers.Find(message.SenderKey);
        if (sender is null)
        {
            throw new IdentityException("The message is signed by an unknown key.");
        }

        CheckSignature(sender.SigningKey, message);
        return new OpenedMessage(sender, message.Kind, message.Payload);
    }

    /// <summary>Opens a blob sealed to <paramref name="recipient"/> with every check of <see cref="Open"/> except
    /// the peer book: the signature is verified under the sender key the message itself carries. So the result
    /// says only that whoever holds that key wrote the message to this instance, never that the sender is a peer;
    /// it is not an <see cref="OpenedMessage"/>. For the reply to an invite code (docs/identity.md).</summary>
    public UnknownSenderMessage OpenUnknown(IIdentityKeys recipient, byte[] blob)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        ArgumentNullException.ThrowIfNull(blob);
        SignedMessage message = Read(recipient, Decrypt(recipient, blob));
        CheckSignature(message.SenderKey, message);
        return new UnknownSenderMessage(message.SenderKey, message.Kind, message.Payload);
    }

    private static byte[] Decrypt(IIdentityKeys recipient, byte[] blob)
    {
        if (blob.Length < HeaderBytes + TagBytes)
        {
            throw new IdentityException("The message is shorter than its header.");
        }

        if (blob[0] != Version)
        {
            throw new IdentityException("The message has an unknown version.");
        }

        if (blob.Length > MaxBlobBytes)
        {
            throw new IdentityException("The message is too large.");
        }

        byte[] ephemeralPublic = blob[1..(1 + KeyBytes)];
        byte[] secret = recipient.Agree(ephemeralPublic);
        byte[] key = DeriveKey(secret, ephemeralPublic, recipient.SealingKey);
        int plainLength = blob.Length - HeaderBytes - TagBytes;
        byte[] plain = new byte[plainLength];
        try
        {
            using AesGcm aes = new(key, TagBytes);
            aes.Decrypt(
                blob.AsSpan(1 + KeyBytes, NonceBytes),
                blob.AsSpan(HeaderBytes, plainLength),
                blob.AsSpan(HeaderBytes + plainLength, TagBytes),
                plain,
                blob.AsSpan(0, HeaderBytes));
        }
        catch (AuthenticationTagMismatchException)
        {
            throw new IdentityException("The message could not be opened.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        return plain;
    }

    /// <summary>The parts of a decrypted signed message that is well formed and addressed to
    /// <paramref name="recipient"/>; its signature is not checked yet.</summary>
    private static SignedMessage Read(IIdentityKeys recipient, byte[] plain)
    {
        const int KindAt = 1 + KeyBytes + KeyBytes;
        if (plain.Length < KindAt + 1 + 1 + 4 + SignatureBytes || plain[0] != Version)
        {
            throw new IdentityException("The message is malformed.");
        }

        int kindLength = plain[KindAt];
        int lengthAt = KindAt + 1 + kindLength;
        if (kindLength == 0 || kindLength > MaxKindLength || plain.Length < lengthAt + 4 + SignatureBytes)
        {
            throw new IdentityException("The message is malformed.");
        }

        int payloadLength = BinaryPrimitives.ReadInt32BigEndian(plain.AsSpan(lengthAt, 4));
        int bodyLength = lengthAt + 4 + payloadLength;
        if (payloadLength < 0 || bodyLength + SignatureBytes != plain.Length)
        {
            throw new IdentityException("The message is malformed.");
        }

        string kind = Encoding.ASCII.GetString(plain, KindAt + 1, kindLength);
        if (!IsKind(kind))
        {
            throw new IdentityException("The message is malformed.");
        }

        if (!plain.AsSpan(1 + KeyBytes, KeyBytes).SequenceEqual(recipient.SigningKey))
        {
            throw new IdentityException("The message is addressed to another instance.");
        }

        return new SignedMessage(
            plain[1..(1 + KeyBytes)],
            kind,
            plain[(lengthAt + 4)..bodyLength],
            SignedBytes(plain.AsSpan(0, bodyLength)),
            plain[bodyLength..]);
    }

    private void CheckSignature(byte[] signingKey, SignedMessage message)
    {
        if (!curve.Verify(signingKey, message.Signed, message.Signature))
        {
            throw new IdentityException("The message signature does not match the sender's key.");
        }
    }

    private static byte[] SignedBytes(ReadOnlySpan<byte> body)
    {
        byte[] signed = new byte[SignContext.Length + body.Length];
        SignContext.CopyTo(signed, 0);
        body.CopyTo(signed.AsSpan(SignContext.Length));
        return signed;
    }

    private static byte[] DeriveKey(byte[] secret, byte[] ephemeralPublic, byte[] recipientSealingKey)
    {
        try
        {
            if (secret.Length != KeyBytes || !secret.AsSpan().ContainsAnyExcept((byte)0))
            {
                throw new IdentityException("The shared secret is all zero.");
            }

            byte[] salt = [.. ephemeralPublic, .. recipientSealingKey];
            return HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, KeyBytes, salt, SealInfo);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }

    private static bool IsKind(string kind)
    {
        if (kind.Length == 0 || kind.Length > MaxKindLength)
        {
            return false;
        }

        foreach (char c in kind)
        {
            if (!(c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A decrypted message before its signature is checked.</summary>
    private sealed class SignedMessage
    {
        public SignedMessage(byte[] senderKey, string kind, byte[] payload, byte[] signed, byte[] signature)
        {
            SenderKey = senderKey;
            Kind = kind;
            Payload = payload;
            Signed = signed;
            Signature = signature;
        }

        public byte[] SenderKey { get; }

        public string Kind { get; }

        public byte[] Payload { get; }

        public byte[] Signed { get; }

        public byte[] Signature { get; }
    }
}

/// <summary>A message that <see cref="Envelope.OpenUnknown"/> decrypted and verified under the signing key it
/// carries: that key, the kind and the payload. The sender is not checked against any peer book, so this is never
/// proof that a peer sent it. Only <see cref="Envelope"/> creates it.</summary>
public sealed class UnknownSenderMessage
{
    private readonly byte[] senderKey;
    private readonly byte[] payload;

    internal UnknownSenderMessage(byte[] senderKey, string kind, byte[] payload)
    {
        this.senderKey = senderKey;
        Kind = kind;
        this.payload = payload;
    }

    /// <summary>A copy of the 32-byte Ed25519 public key the message names as its sender and is signed
    /// with.</summary>
    public byte[] SenderKey => senderKey.ToArray();

    public string Kind { get; }

    /// <summary>A copy of the payload bytes (untrusted content from an unknown sender).</summary>
    public byte[] Payload => payload.ToArray();
}
