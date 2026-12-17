using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Verdict.Core.Identity;

namespace Verdict.Core.Tests.Identity;

/// <summary>AC-5: the invite code's format, its parse refusals and the check over the whole card.</summary>
public sealed class InviteCodeTests
{
    private static readonly byte[] Card = Encoding.UTF8.GetBytes("verdict-peer-v1.QW5u.c2lnbg.c2VhbA.Y2hlY2s");

    [Fact]
    public void Create_WritesPrefixIdAndCheck()
    {
        FixedRandomSource random = new(7);
        byte[] expectedId = new FixedRandomSource(7).GetBytes(16);
        byte[] hashed = SHA256.HashData([.. Encoding.ASCII.GetBytes("verdict-invite-v1\n"), .. Card]);

        InviteCode code = InviteCode.Create(random, Card);

        string[] parts = code.Text.Split('.');
        Assert.Equal(3, parts.Length);
        Assert.Equal("verdict-invite-v1", parts[0]);
        Assert.Equal(Base64Url.EncodeToString(expectedId), parts[1]);
        Assert.Equal(Base64Url.EncodeToString(hashed.AsSpan(0, 16)), parts[2]);
        Assert.Equal(22, parts[1].Length);
        Assert.Equal(22, parts[2].Length);
        Assert.Equal(63, code.Text.Length);
        Assert.Equal(parts[1], code.Id);
        Assert.True(InviteCode.IsId(code.Id));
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
                "verdict-invite-v1",
                "verdict-invite-v1." + Part,
                "verdict-invite-v1." + Part + "." + Part + "." + Part,
                "verdict-invite-v2." + Part + "." + Part,
                "Verdict-Invite-v1." + Part + "." + Part,
                "verdict-peer-v1." + Part + "." + Part,
                // 15 and 17 bytes
                "verdict-invite-v1.AAAAAAAAAAAAAAAAAAAA." + Part,
                "verdict-invite-v1." + Part + ".AAAAAAAAAAAAAAAAAAAAAAA",
                // 22 characters with spare bits set: decodes to 16 bytes, but is not the canonical form
                "verdict-invite-v1.AAAAAAAAAAAAAAAAAAAAAB." + Part,
                "verdict-invite-v1." + Part + ".AAAAAAAAAAAAAAAAAAAAAB",
                // padding, the other base64 alphabet, inner white space
                "verdict-invite-v1." + Part + "==." + Part,
                "verdict-invite-v1.AAAAAAAAAAAAAAAAAAAA+A." + Part,
                "verdict-invite-v1.AAAAAAAAAAAAAAAAAAAA/A." + Part,
                "verdict-invite-v1." + Part + " ." + Part,
                // over 80 characters
                "verdict-invite-v1." + Part + "." + Part + new string('A', 18),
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
}
