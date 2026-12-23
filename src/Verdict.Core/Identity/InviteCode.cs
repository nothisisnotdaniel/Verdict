using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Verdict.Core.Identity;

/// <summary>A one-time invite code (docs/identity.md, "Invite code"):
/// <c>verdict-invite-v2.&lt;secret&gt;.&lt;check&gt;</c>, both parts canonical base64url without padding (22
/// characters each, 63 in all). <c>secret</c> is 16 random bytes that only the two users hold. The relay keeps the
/// inviter's card under <see cref="Id"/>, the first 16 bytes of SHA-256 over ASCII <c>verdict-invite-id-v2\n</c>
/// and the secret, so it never sees the secret. <c>check</c> is the first 16 bytes of SHA-256 over ASCII
/// <c>verdict-invite-v2\n</c> followed by the exact card bytes uploaded. The invitee proves it holds the code with
/// <see cref="ReplyProof"/>: HMAC-SHA256 over its own card under the reply key, SHA-256 over ASCII
/// <c>verdict-invite-reply-v2\n</c> and the secret. <c>v1</c> codes are not read. <see cref="Clear"/> zeroes the reply
/// key once the code's use ends; a cleared code proves and makes no reply.</summary>
public sealed class InviteCode
{
    public const string Prefix = "verdict-invite-v2";

    /// <summary>The bytes of the secret, of the id and of the check.</summary>
    public const int PartBytes = 16;

    /// <summary>The bytes of a reply proof (HMAC-SHA256).</summary>
    public const int ProofBytes = 32;

    /// <summary>Longer than any valid code (63 characters).</summary>
    private const int MaxLength = 80;

    private const string Domain = Prefix + "\n";

    private const string IdDomain = "verdict-invite-id-v2\n";

    private const string ReplyDomain = "verdict-invite-reply-v2\n";

    private readonly byte[] check;

    private readonly byte[] replyKey;

    private InviteCode(byte[] secret, byte[] check)
    {
        this.check = check;
        Id = Base64Url.EncodeToString(Hash(IdDomain, secret).AsSpan(0, PartBytes));
        replyKey = Hash(ReplyDomain, secret);
        Text = Prefix + "." + Base64Url.EncodeToString(secret) + "." + Base64Url.EncodeToString(check);
    }

    /// <summary>The id as the relay takes it: canonical base64url of 16 bytes (22 characters), derived from the
    /// secret; never the secret itself.</summary>
    public string Id { get; }

    /// <summary>The whole code, as the user shares it.</summary>
    public string Text { get; }

    /// <summary>True only when every byte of the reply key is 0, as after <see cref="Clear"/>; reads the buffer
    /// itself.</summary>
    public bool IsCleared
    {
        get
        {
            foreach (byte b in replyKey)
            {
                if (b != 0)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>A new code for <paramref name="card"/> (the exact bytes uploaded) with a secret of 16 bytes drawn
    /// from <paramref name="random"/>.</summary>
    public static InviteCode Create(IRandomSource random, byte[] card)
    {
        ArgumentNullException.ThrowIfNull(random);
        ArgumentNullException.ThrowIfNull(card);
        byte[] secret = random.GetBytes(PartBytes);
        if (secret.Length != PartBytes)
        {
            throw new ArgumentException("The random source did not give 16 bytes.", nameof(random));
        }

        return new InviteCode(secret, Hash(Domain, card)[..PartBytes]);
    }

    /// <summary>Reads a code (outer white space is ignored); throws <see cref="IdentityException"/> "The invite code
    /// is not valid." for a text over 80 characters, a part count other than three, another prefix (a <c>v1</c> code
    /// too), or a part that is not canonical base64url of 16 bytes.</summary>
    public static InviteCode Parse(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        string text = code.Trim();
        if (text.Length > MaxLength)
        {
            throw Invalid();
        }

        string[] parts = text.Split('.');
        if (parts.Length != 3 || !string.Equals(parts[0], Prefix, StringComparison.Ordinal))
        {
            throw Invalid();
        }

        if (!IsPart(parts[1], out byte[] secret) || !IsPart(parts[2], out byte[] check))
        {
            throw Invalid();
        }

        return new InviteCode(secret, check);
    }

    /// <summary>True for an id as the relay takes it: canonical base64url (no padding) of 16 bytes. The same rule
    /// as the relay's <c>InviteEndpoints.IsId</c> (the relay does not reference Core): change both together.</summary>
    public static bool IsId(string? id)
    {
        return id is not null && IsPart(id, out _);
    }

    /// <summary>True only when <paramref name="card"/> is byte for byte the card the code was made for (compared in
    /// fixed time).</summary>
    public bool Matches(byte[] card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return CryptographicOperations.FixedTimeEquals(check, Hash(Domain, card).AsSpan(0, PartBytes));
    }

    /// <summary>The invitee's proof that it holds this code, for the reply that carries <paramref name="card"/>
    /// (the invitee's own card bytes): HMAC-SHA256 over the card under the reply key, 32 bytes. The relay cannot
    /// make one: it never sees the secret. Throws <see cref="InvalidOperationException"/> "The invite code was
    /// cleared." after <see cref="Clear"/>.</summary>
    public byte[] ReplyProof(byte[] card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (IsCleared)
        {
            throw new InvalidOperationException("The invite code was cleared.");
        }

        return HMACSHA256.HashData(replyKey, card);
    }

    /// <summary>True only when <paramref name="proof"/> is <see cref="ReplyProof"/> of exactly
    /// <paramref name="card"/> under this code (compared in fixed time). False, with no HMAC computed, after
    /// <see cref="Clear"/>: an all-zero key proves nothing.</summary>
    public bool ProvesReply(byte[] card, byte[] proof)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(proof);
        if (IsCleared)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(replyKey, card), proof);
    }

    /// <summary>Zeroes the reply key (<see cref="CryptographicOperations.ZeroMemory"/>) once the code's use ends, so
    /// a memory dump holds less key material. Can be called more than once. Afterwards <see cref="IsCleared"/> is
    /// true, <see cref="ProvesReply"/> returns false and <see cref="ReplyProof"/> throws; <see cref="Id"/>,
    /// <see cref="Text"/> and <see cref="Matches"/> work as before. Not safe to call while another thread uses the
    /// code.</summary>
    public void Clear()
    {
        CryptographicOperations.ZeroMemory(replyKey);
    }

    private static byte[] Hash(string domain, byte[] bytes)
    {
        byte[] prefix = Encoding.ASCII.GetBytes(domain);
        byte[] input = new byte[prefix.Length + bytes.Length];
        prefix.CopyTo(input, 0);
        bytes.CopyTo(input, prefix.Length);
        return SHA256.HashData(input);
    }

    private static bool IsPart(string part, out byte[] bytes)
    {
        bytes = [];
        if (part.Length != 22)
        {
            return false;
        }

        foreach (char c in part)
        {
            bool ok = c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_';
            if (!ok)
            {
                return false;
            }
        }

        byte[] decoded;
        try
        {
            decoded = Base64Url.DecodeFromChars(part);
        }
        catch (FormatException)
        {
            return false;
        }

        bool canonical = string.Equals(Base64Url.EncodeToString(decoded), part, StringComparison.Ordinal);
        if (decoded.Length != PartBytes || !canonical)
        {
            return false;
        }

        bytes = decoded;
        return true;
    }

    /// <summary>The one refusal of <see cref="Parse"/>: it does not say which rule failed.</summary>
    private static IdentityException Invalid()
    {
        return new IdentityException("The invite code is not valid.");
    }
}
