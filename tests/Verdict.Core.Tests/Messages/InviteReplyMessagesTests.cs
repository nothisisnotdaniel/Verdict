using System.Buffers.Text;
using System.Text;
using Verdict.Core.Identity;
using Verdict.Core.Messages;

namespace Verdict.Core.Tests.Messages;

/// <summary>Job 749 AC-4: the <c>invite-reply</c> payload <c>{"card","proof"}</c> round-trips and its strict reader
/// refuses every other shape with one fixed text.</summary>
public sealed class InviteReplyMessagesTests
{
    private const string Card = "verdict-peer-v1.QW5u.c2lnbg.c2VhbA.Y2hlY2s";

    private static readonly byte[] Proof = Enumerable.Range(1, 32).Select(value => (byte)value).ToArray();

    private static readonly string ProofText = Base64Url.EncodeToString(Proof);

    [Fact]
    public void Payload_RoundTrips()
    {
        byte[] payload = InviteReplyMessages.Payload(Card, Proof);

        InviteReplyPayload read = InviteReplyMessages.Read(payload);

        Assert.Equal("invite-reply", InviteReplyMessages.Kind);
        Assert.Equal(Card, read.Card);
        Assert.Equal(Proof, read.Proof);
        Assert.Equal(
            "{\"card\":\"" + Card + "\",\"proof\":\"" + ProofText + "\"}", Encoding.UTF8.GetString(payload));
    }

    [Fact]
    public void Read_TakesACardOf512Characters_AndRefusesOneOf513()
    {
        string longest = new('a', 512);

        Assert.Equal(longest, InviteReplyMessages.Read(InviteReplyMessages.Payload(longest, Proof)).Card);
        Refused(InviteReplyMessages.Payload(longest + "a", Proof));
    }

    public static TheoryData<string> BadPayloads
    {
        get
        {
            string proof = Base64Url.EncodeToString(Proof);
            string card = "\"card\":\"" + Card + "\"";
            return new TheoryData<string>
            {
                // missing, extra and duplicate properties; another root
                "{}",
                "{" + card + "}",
                "{\"proof\":\"" + proof + "\"}",
                "{" + card + ",\"proof\":\"" + proof + "\",\"name\":\"Ann\"}",
                "{" + card + "," + card + ",\"proof\":\"" + proof + "\"}",
                "{" + card + ",\"proof\":\"" + proof + "\",\"proof\":\"" + proof + "\"}",
                "[]",
                "\"" + Card + "\"",
                "",
                "{" + card + ",\"proof\":\"" + proof + "\"} x",
                // not strings
                "{\"card\":1,\"proof\":\"" + proof + "\"}",
                "{\"card\":null,\"proof\":\"" + proof + "\"}",
                "{" + card + ",\"proof\":null}",
                "{" + card + ",\"proof\":[1,2]}",
                // a proof of 31 and of 33 bytes, an empty one
                "{" + card + ",\"proof\":\"" + Base64Url.EncodeToString(Proof.AsSpan(0, 31)) + "\"}",
                "{" + card + ",\"proof\":\"" + Base64Url.EncodeToString([.. Proof, (byte)1]) + "\"}",
                "{" + card + ",\"proof\":\"\"}",
                // 43 characters with spare bits set (not canonical), padding, the other alphabet, white space
                "{" + card + ",\"proof\":\"" + proof[..42] + "B\"}",
                "{" + card + ",\"proof\":\"" + proof + "=\"}",
                "{" + card + ",\"proof\":\"" + proof[..41] + "+/\"}",
                "{" + card + ",\"proof\":\"" + proof[..42] + " \"}",
            };
        }
    }

    [Theory]
    [MemberData(nameof(BadPayloads))]
    public void Read_RefusesABadPayload(string json)
    {
        Refused(Encoding.UTF8.GetBytes(json));
    }

    private static void Refused(byte[] payload)
    {
        IdentityException error = Assert.Throws<IdentityException>(() => InviteReplyMessages.Read(payload));

        Assert.Equal("The invite reply payload is not valid.", error.Message);
        Assert.Equal(InviteReplyMessages.Error, error.Message);
    }
}
