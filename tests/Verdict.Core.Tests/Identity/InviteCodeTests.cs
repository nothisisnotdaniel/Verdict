using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Verdict.Core.Identity;

namespace Verdict.Core.Tests.Identity;

/// <summary>The invite code's format, its parse refusals and the check over the whole card (job 743 AC-5); the
/// <c>v2</c> code with a secret the relay never sees, its derived id and the reply proof (job 749 AC-1,
/// AC-2).</summary>
public sealed class InviteCodeTests
{
    private static readonly byte[] Card = Encoding.UTF8.GetBytes("verdict-peer-v1.QW5u.c2lnbg.c2VhbA.Y2hlY2s");

    [Fact]
    public void Create_WritesPrefixSecretAndCheck_AndDerivesTheId()
    {
        FixedRandomSource random = new(7);
        byte[] secret = new FixedRandomSource(7).GetBytes(16);
        byte[] hashed = SHA256.HashData([.. Encoding.ASCII.GetBytes("verdict-invite-v2\n"), .. Card]);
        byte[] id = SHA256.HashData([.. Encoding.ASCII.GetBytes("verdict-invite-id-v2\n"), .. secret]);

        InviteCode code = InviteCode.Create(random, Card);

        string[] parts = code.Text.Split('.');
        Assert.Equal(3, parts.Length);
        Assert.Equal("verdict-invite-v2", parts[0]);
        Assert.Equal(Base64Url.EncodeToString(secret), parts[1]);
        Assert.Equal(Base64Url.EncodeToString(hashed.AsSpan(0, 16)), parts[2]);
        Assert.Equal(22, parts[1].Length);
        Assert.Equal(22, parts[2].Length);
        Assert.Equal(63, code.Text.Length);
        Assert.Equal(Base64Url.EncodeToString(id.AsSpan(0, 16)), code.Id);
        Assert.NotEqual(parts[1], code.Id);
        Assert.True(InviteCode.IsId(code.Id));
    }

    // Job 749 AC-1: the fixed vectors of the spec (secret 0…15, card "card", reply card "reply").
    [Fact]
    public void V2_FixedVectors()
    {
        byte[] card = Encoding.ASCII.GetBytes("card");
        byte[] reply = Encoding.ASCII.GetBytes("reply");

        InviteCode made = InviteCode.Create(new CountingRandomSource(), card);
        InviteCode parsed = InviteCode.Parse(made.Text);

        Assert.Equal("verdict-invite-v2.AAECAwQFBgcICQoLDA0ODw.bvg7P5iDnAbI3w1Zzp5EiA", made.Text);
        Assert.Equal("u0-40U0kFJA8WRdPcl4Tow", made.Id);
        Assert.Equal("qhXA4UqaOj0MYsqgIM2EgBE5GeIscH3NbE2UTW4h2OQ", Base64Url.EncodeToString(made.ReplyProof(reply)));
        Assert.Equal(made.Id, parsed.Id);
        Assert.Equal(made.ReplyProof(reply), parsed.ReplyProof(reply));
        Assert.Equal(32, made.ReplyProof(reply).Length);
        Assert.True(parsed.Matches(card));
        Assert.True(parsed.ProvesReply(reply, made.ReplyProof(reply)));
    }

    // Job 749 AC-1: the proof holds for exactly its card and its 32 bytes.
    [Fact]
    public void ProvesReply_IsFalseForAnyChangedCardOrProofByte()
    {
        byte[] reply = Encoding.ASCII.GetBytes("reply");
        InviteCode code = InviteCode.Create(new CountingRandomSource(), Encoding.ASCII.GetBytes("card"));
        byte[] proof = code.ReplyProof(reply);

        for (int i = 0; i < reply.Length; i++)
        {
            byte[] changed = [.. reply];
            changed[i] ^= 1;
            Assert.False(code.ProvesReply(changed, proof));
        }

        for (int i = 0; i < proof.Length; i++)
        {
            byte[] changed = [.. proof];
            changed[i] ^= 0x80;
            Assert.False(code.ProvesReply(reply, changed));
        }

        Assert.False(code.ProvesReply([.. reply, (byte)'\n'], proof));
        Assert.False(code.ProvesReply(reply, proof[..31]));
        Assert.False(code.ProvesReply(reply, [.. proof, (byte)0]));
        Assert.False(code.ProvesReply(reply, []));
        // Another code (another secret) proves nothing here.
        InviteCode other = InviteCode.Create(new FixedRandomSource(7), Encoding.ASCII.GetBytes("card"));
        Assert.False(code.ProvesReply(reply, other.ReplyProof(reply)));
        Assert.True(code.ProvesReply(reply, proof));
    }

    [Fact]
    public void Create_DrawsANewIdEachTime()
    {
        FixedRandomSource random = new(7);

        InviteCode first = InviteCode.Create(random, Card);
        InviteCode second = InviteCode.Create(random, Card);

        Assert.NotEqual(first.Id, second.Id);
    }

    [Fact]
    public void Parse_ReadsWhatCreateWrote_AndIgnoresOuterWhiteSpace()
    {
        InviteCode made = InviteCode.Create(new FixedRandomSource(7), Card);

        InviteCode parsed = InviteCode.Parse(" \t" + made.Text + "\r\n");

        Assert.Equal(made.Id, parsed.Id);
        Assert.Equal(made.Text, parsed.Text);
        Assert.True(parsed.Matches(Card));
    }

    [Fact]
    public void Matches_OnlyTheExactCardBytes()
    {
        InviteCode code = InviteCode.Create(new FixedRandomSource(7), Card);
        byte[] flipped = [.. Card];
        flipped[^1] ^= 1;

        Assert.True(code.Matches([.. Card]));
        Assert.False(code.Matches(flipped));
        Assert.False(code.Matches([.. Card, (byte)'\n']));
        Assert.False(code.Matches(Card[..^1]));
        Assert.False(code.Matches([]));
    }

    public static TheoryData<string> BadCodes
    {
        get
        {
            const string Part = "AAAAAAAAAAAAAAAAAAAAAA"; // 16 zero bytes
            return new TheoryData<string>
            {
                "",
                "verdict-invite-v2",
                "verdict-invite-v2." + Part,
                "verdict-invite-v2." + Part + "." + Part + "." + Part,
                // Job 749 AC-2: a v1 code is no longer read, and no later version either
                "verdict-invite-v1." + Part + "." + Part,
                "verdict-invite-v3." + Part + "." + Part,
                "Verdict-Invite-v2." + Part + "." + Part,
                "verdict-peer-v1." + Part + "." + Part,
                // 15 and 17 bytes
                "verdict-invite-v2.AAAAAAAAAAAAAAAAAAAA." + Part,
                "verdict-invite-v2." + Part + ".AAAAAAAAAAAAAAAAAAAAAAA",
                // 22 characters with spare bits set: decodes to 16 bytes, but is not the canonical form
                "verdict-invite-v2.AAAAAAAAAAAAAAAAAAAAAB." + Part,
                "verdict-invite-v2." + Part + ".AAAAAAAAAAAAAAAAAAAAAB",
                // padding, the other base64 alphabet, inner white space
                "verdict-invite-v2." + Part + "==." + Part,
                "verdict-invite-v2.AAAAAAAAAAAAAAAAAAAA+A." + Part,
                "verdict-invite-v2.AAAAAAAAAAAAAAAAAAAA/A." + Part,
                "verdict-invite-v2." + Part + " ." + Part,
                // over 80 characters
                "verdict-invite-v2." + Part + "." + Part + new string('A', 18),
                new string('A', 81),
            };
        }
    }

    [Theory]
    [MemberData(nameof(BadCodes))]
    public void Parse_RefusesABadCode(string text)
    {
        IdentityException error = Assert.Throws<IdentityException>(() => InviteCode.Parse(text));

        Assert.Equal("The invite code is not valid.", error.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAB")]
    [InlineData("AAAAAAAAAAAAAAAAAAAA+A")]
    public void IsId_RefusesWhatTheRelayRefuses(string? id)
    {
        Assert.False(InviteCode.IsId(id));
    }

    // Job 824 AC-1, AC-3: a fresh code is not cleared; Clear zeroes the reply key, and a cleared code proves and
    // makes no reply while its id, text and card check stay.
    [Fact]
    public void Clear_ZeroesTheReplyKey_AndAClearedCodeProvesNothing()
    {
        byte[] card = Encoding.ASCII.GetBytes("card");
        byte[] reply = Encoding.ASCII.GetBytes("reply");
        InviteCode made = InviteCode.Create(new FixedRandomSource(7), card);
        InviteCode parsed = InviteCode.Parse(made.Text);
        Assert.False(made.IsCleared);
        Assert.False(parsed.IsCleared);
        byte[] proof = made.ReplyProof(reply);
        Assert.True(parsed.ProvesReply(reply, proof));
        string id = parsed.Id;
        string text = parsed.Text;

        parsed.Clear();

        Assert.True(parsed.IsCleared);
        Assert.False(parsed.ProvesReply(reply, proof));
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => parsed.ReplyProof(reply));
        Assert.Equal("The invite code was cleared.", error.Message);
        Assert.Equal(id, parsed.Id);
        Assert.Equal(text, parsed.Text);
        Assert.True(parsed.Matches(card));
        Assert.False(parsed.Matches(reply));
        Assert.False(made.IsCleared);
        Assert.True(made.ProvesReply(reply, proof));
    }

    // Job 824 AC-3: a second Clear does nothing more and does not throw.
    [Fact]
    public void Clear_Twice_DoesNotThrow()
    {
        InviteCode code = InviteCode.Create(new FixedRandomSource(7), Card);

        code.Clear();
        code.Clear();

        Assert.True(code.IsCleared);
    }

    // Job 824 AC-3: the proof of an all-zero key is refused too, so a cleared code cannot be forged against.
    [Fact]
    public void ProvesReply_OfACleared_RefusesTheZeroKeyProof()
    {
        byte[] reply = Encoding.ASCII.GetBytes("reply");
        InviteCode code = InviteCode.Create(new FixedRandomSource(7), Card);
        code.Clear();

        Assert.False(code.ProvesReply(reply, HMACSHA256.HashData(new byte[32], reply)));
    }

    /// <summary>Gives the bytes 0, 1, 2, … (the secret of the spec's vectors).</summary>
    private sealed class CountingRandomSource : IRandomSource
    {
        public byte[] GetBytes(int count)
        {
            byte[] bytes = new byte[count];
            for (int i = 0; i < count; i++)
            {
                bytes[i] = (byte)i;
            }

            return bytes;
        }
    }
}
