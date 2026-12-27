using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Verdict.Core.Identity;

namespace Verdict.Core.Tests.Identity;

/// <summary>AC-5: the peer card format, its round trip and every refusal.</summary>
public sealed class PeerCardTests
{
    private static readonly byte[] SigningKey = Instances.Bytes(1);
    private static readonly byte[] SealingKey = Instances.Bytes(101);

    [Fact]
    public void FormatGivesOneLineOfFiveBase64UrlPartsWithACheck()
    {
        PublicIdentity ann = new("Ann", SigningKey, SealingKey);

        string card = PeerCard.Format(ann);

        string body = "verdict-peer-v1." + Encode(Encoding.UTF8.GetBytes("Ann")) + "." + Encode(SigningKey) + "."
            + Encode(SealingKey);
        string check = Encode(SHA256.HashData(Encoding.ASCII.GetBytes(body))[..4]);
        Assert.Equal(body + "." + check, card);
        Assert.DoesNotContain('\n', card);
        Assert.DoesNotContain('=', card);
    }

    [Theory]
    [InlineData("Ann")]
    [InlineData("Zoë Müller-Łukasz 🙂")]
    [InlineData("a.b c\n<script>")]
    public void ParseOfFormatGivesTheIdentityBack(string name)
    {
        PublicIdentity identity = new(name, SigningKey, SealingKey);

        PublicIdentity parsed = PeerCard.Parse(PeerCard.Format(identity));

        Assert.Equal(identity, parsed);
        Assert.Equal(name, parsed.Name);
    }

    [Fact]
    public void ANameOfExactly100BytesIsAccepted()
    {
        PublicIdentity identity = new(new string('x', 98) + "é", SigningKey, SealingKey);

        Assert.Equal(identity, PeerCard.Parse("  " + PeerCard.Format(identity) + "\n"));
    }

    public static TheoryData<string, string> Refusals()
    {
        string name = Encode(Encoding.UTF8.GetBytes("Ann"));
        string sign = Encode(SigningKey);
        string seal = Encode(SealingKey);
        string good = Card("verdict-peer-v1", name, sign, seal);
        string goodCheck = good[(good.LastIndexOf('.') + 1)..];
        return new TheoryData<string, string>
        {
            { Card("verdict-peer-v2", name, sign, seal), "The peer card does not start with verdict-peer-v1." },
            { Card("Verdict-peer-v1", name, sign, seal), "The peer card does not start with verdict-peer-v1." },
            { "verdict-peer-v1." + name + "." + sign + "." + seal, "The peer card does not have five parts." },
            { good + ".extra", "The peer card does not have five parts." },
            { "", "The peer card does not have five parts." },
            { Card("verdict-peer-v1", name, sign.Replace('-', '+').Replace('_', '/'), seal) + "+",
                "A peer card part is not base64url." },
            { Card("verdict-peer-v1", name + "=", sign, seal), "A peer card part is not base64url." },
            { Card("verdict-peer-v1", name, sign, seal + "*"), "A peer card part is not base64url." },
            { Card("verdict-peer-v1", name, sign + "BB", seal), "A peer card part is not base64url." },
            { Card("verdict-peer-v1", name, Encode(Instances.Bytes(1, 31)), seal),
                "A public key does not have 32 bytes." },
            { Card("verdict-peer-v1", name, sign, Encode(Instances.Bytes(1, 33))),
                "A public key does not have 32 bytes." },
            { Card("verdict-peer-v1", "", sign, seal), "The name is blank." },
            { Card("verdict-peer-v1", Encode(Encoding.UTF8.GetBytes(" \t ")), sign, seal), "The name is blank." },
            { Card("verdict-peer-v1", Encode(Encoding.UTF8.GetBytes(new string('x', 101))), sign, seal),
                "The name is longer than 100 bytes." },
            { Card("verdict-peer-v1", Encode([0xC3, 0x28]), sign, seal), "The name is not valid UTF-8." },
            { good[..good.LastIndexOf('.')] + "." + Encode([0, 0, 0, 0]), "The peer card check does not match." },
            { "verdict-peer-v1." + Encode(Encoding.UTF8.GetBytes("Bob")) + "." + sign + "." + seal + "." + goodCheck,
                "The peer card check does not match." },
            { good + new string(' ', 600) + "x", "The peer card is too long." },
        };
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public void ParseRefusesEveryBadCard(string card, string message)
    {
        IdentityException error = Assert.Throws<IdentityException>(() => PeerCard.Parse(card));

        Assert.Equal(message, error.Message);
    }

    private static string Card(string prefix, string name, string sign, string seal)
    {
        string body = prefix + "." + name + "." + sign + "." + seal;
        return body + "." + Encode(SHA256.HashData(Encoding.ASCII.GetBytes(body))[..4]);
    }

    private static string Encode(byte[] bytes)
    {
        return Base64Url.EncodeToString(bytes);
    }
}
