using System.Text;
using Verdict.Core.Identity;
using Verdict.Core.Messages;

namespace Verdict.Core.Tests.Messages;

/// <summary>Job 996 AC-9: the <c>cap-refusal</c> payload <c>{"requestId","item","itemId"}</c> round-trips exactly and
/// its strict reader refuses every other shape with one fixed text.</summary>
public sealed class CapRefusalMessagesTests
{
    [Theory]
    [InlineData("suggestion")]
    [InlineData("comment")]
    public void Payload_RoundTrips(string item)
    {
        byte[] payload = CapRefusalMessages.Payload("r1", item, "s-9_X");

        CapRefusalPayload read = CapRefusalMessages.Read(payload);

        Assert.Equal("cap-refusal", CapRefusalMessages.Kind);
        Assert.Equal("r1", read.RequestId);
        Assert.Equal(item, read.Item);
        Assert.Equal("s-9_X", read.ItemId);
        Assert.Equal(item == "suggestion", read.IsSuggestion);
        Assert.Equal(
            "{\"requestId\":\"r1\",\"item\":\"" + item + "\",\"itemId\":\"s-9_X\"}",
            Encoding.UTF8.GetString(payload));
        Assert.Equal(payload, CapRefusalMessages.Payload(read.RequestId, read.Item, read.ItemId));
    }

    public static TheoryData<string> BadPayloads
    {
        get
        {
            string request = "\"requestId\":\"r1\"";
            string item = "\"item\":\"comment\"";
            string id = "\"itemId\":\"c1\"";
            return new TheoryData<string>
            {
                // missing, extra and duplicate properties; another root
                "{}",
                "{" + item + "," + id + "}",
                "{" + request + "," + id + "}",
                "{" + request + "," + item + "}",
                "{" + request + "," + item + "," + id + ",\"text\":\"x\"}",
                "{" + request + "," + request + "," + item + "," + id + "}",
                "{" + request + "," + item + "," + item + "," + id + "}",
                "{" + request + "," + item + "," + id + "," + id + "}",
                "[]",
                "\"r1\"",
                "",
                "{" + request + "," + item + "," + id + "} x",
                // another item name
                "{" + request + ",\"item\":\"Comment\"," + id + "}",
                "{" + request + ",\"item\":\"verdict\"," + id + "}",
                "{" + request + ",\"item\":\"\"," + id + "}",
                // wrong types
                "{\"requestId\":1," + item + "," + id + "}",
                "{" + request + ",\"item\":null," + id + "}",
                "{" + request + "," + item + ",\"itemId\":null}",
                "{" + request + "," + item + ",\"itemId\":[\"c1\"]}",
                // bad ids
                "{\"requestId\":\"\"," + item + "," + id + "}",
                "{\"requestId\":\"r 1\"," + item + "," + id + "}",
                "{" + request + "," + item + ",\"itemId\":\"c/1\"}",
                "{" + request + "," + item + ",\"itemId\":\"" + new string('a', 65) + "\"}",
            };
        }
    }

    [Theory]
    [MemberData(nameof(BadPayloads))]
    public void Read_RefusesABadPayload(string json)
    {
        IdentityException error = Assert.Throws<IdentityException>(
            () => CapRefusalMessages.Read(Encoding.UTF8.GetBytes(json)));

        Assert.Equal("The cap refusal payload is not valid.", error.Message);
        Assert.Equal(CapRefusalMessages.Error, error.Message);
    }
}
