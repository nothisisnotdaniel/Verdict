using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Verdict.Core.Identity;

/// <summary>A one-time invite code (docs/identity.md, "Invite code"):
/// <c>verdict-invite-v1.&lt;id&gt;.&lt;check&gt;</c>, both parts canonical base64url without padding (22 characters
/// each, 63 in all). <c>id</c> is 16 random bytes, the name the relay keeps the inviter's card under;
/// <c>check</c> is the first 16 bytes of SHA-256 over ASCII <c>verdict-invite-v1\n</c> followed by the exact card
/// bytes uploaded. The relay never sees the check, so it cannot hand out another card that passes
/// <see cref="Matches"/>.</summary>
public sealed class InviteCode
{
    public const string Prefix = "verdict-invite-v1";

    /// <summary>The bytes of the id and of the check.</summary>
    public const int PartBytes = 16;

    /// <summary>Longer than any valid code (63 characters).</summary>
    private const int MaxLength = 80;

    private const string Domain = Prefix + "\n";

    private readonly byte[] check;

    private InviteCode(string id, byte[] check)
    {
        Id = id;
        this.check = check;
        Text = Prefix + "." + id + "." + Base64Url.EncodeToString(check);
    }

    /// <summary>The id as the relay takes it: canonical base64url of 16 bytes (22 characters).</summary>
    public string Id { get; }

    /// <summary>The whole code, as the user shares it.</summary>
    public string Text { get; }

    /// <summary>A new code for <paramref name="card"/> (the exact bytes uploaded) with an id of 16 bytes drawn from
    /// <paramref name="random"/>.</summary>
    public static InviteCode Create(IRandomSource random, byte[] card)
    {
        ArgumentNullException.ThrowIfNull(random);
        ArgumentNullException.ThrowIfNull(card);
        byte[] id = random.GetBytes(PartBytes);
        if (id.Length != PartBytes)
        {
            throw new ArgumentException("The random source did not give 16 bytes.", nameof(random));
        }

        return new InviteCode(Base64Url.EncodeToString(id), CheckOf(card));
    }

    /// <summary>Reads a code (outer white space is ignored); throws <see cref="IdentityException"/> "The invite code
    /// is not valid." for a text over 80 characters, a part count other than three, another prefix, or a part that
    /// is not canonical base64url of 16 bytes.</summary>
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

        if (!IsPart(parts[1], out _) || !IsPart(parts[2], out byte[] check))
        {
            throw Invalid();
        }

        return new InviteCode(parts[1], check);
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
        return CryptographicOperations.FixedTimeEquals(check, CheckOf(card));
    }

    private static byte[] CheckOf(byte[] card)
    {
        byte[] domain = Encoding.ASCII.GetBytes(Domain);
        byte[] input = new byte[domain.Length + card.Length];
        domain.CopyTo(input, 0);
        card.CopyTo(input, domain.Length);
        return SHA256.HashData(input)[..PartBytes];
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
