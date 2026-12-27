using System.Net;

namespace Verdict.Relay.Tests;

/// <summary>AC-5: GET and DELETE need a valid signature by the key in the path; every failure is the same
/// 401.</summary>
public sealed class AuthTests
{
    public static TheoryData<string, string> Failures()
    {
        string[] cases =
        [
            "missing timestamp", "missing nonce", "missing signature", "wrong key", "other method", "other path",
            "301 s early", "301 s late", "nonce 15 bytes", "nonce 65 bytes", "nonce not base64url",
            "signature not base64url", "timestamp not a number", "reused nonce",
        ];
        TheoryData<string, string> rows = [];
        foreach (string method in new[] { "GET", "DELETE" })
        {
            foreach (string name in cases)
            {
                rows.Add(method, name);
            }
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task InvalidSignedRequestReturnsTheSame401AndChangesNothing(string method, string failure)
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        string id = await Relays.PostedIdAsync(host.Client, Relays.Ann.Mailbox, [7]);
        HttpMethod verb = method == "GET" ? HttpMethod.Get : HttpMethod.Delete;
        string path = method == "GET"
            ? "/mailboxes/" + Relays.Ann.Mailbox
            : "/mailboxes/" + Relays.Ann.Mailbox + "/messages/" + id;
        if (failure == "reused nonce")
        {
            string listPath = "/mailboxes/" + Relays.Ann.Mailbox;
            using HttpRequestMessage first = Relays.Ann.Signed(HttpMethod.Get, listPath, Relays.Start, Nonces.Of(9));
            using HttpResponseMessage firstResponse = await host.Client.SendAsync(first);
            Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        }

        long noncesBefore = Relays.CountNonces(host.DatabaseFile);
        using HttpRequestMessage request = Build(failure, verb, path);
        using HttpResponseMessage response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("unauthorized", await response.Content.ReadAsStringAsync());
        Assert.Equal(1, Relays.CountMessages(host.DatabaseFile));
        Assert.Equal(noncesBefore, Relays.CountNonces(host.DatabaseFile));
    }

    [Theory]
    [InlineData(-300)]
    [InlineData(300)]
    [InlineData(0)]
    public async Task TimestampWithin300SecondsIsAccepted(int offsetSeconds)
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        string id = await Relays.PostedIdAsync(host.Client, Relays.Ann.Mailbox, [7]);
        DateTimeOffset at = Relays.Start.AddSeconds(offsetSeconds);

        string listPath = "/mailboxes/" + Relays.Ann.Mailbox;
        using HttpRequestMessage get = Relays.Ann.Signed(HttpMethod.Get, listPath, at, Nonces.Of(1));
        using HttpResponseMessage listed = await host.Client.SendAsync(get);
        using HttpRequestMessage delete = Relays.Ann.Signed(
            HttpMethod.Delete,
            "/mailboxes/" + Relays.Ann.Mailbox + "/messages/" + id,
            at,
            Nonces.Of(2));
        using HttpResponseMessage deleted = await host.Client.SendAsync(delete);

        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    [Fact]
    public async Task NonceReusedAfterARestartOnTheSameDataFolderIsRefused()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        string path = "/mailboxes/" + Relays.Ann.Mailbox;
        using HttpRequestMessage first = Relays.Ann.Signed(HttpMethod.Get, path, Relays.Start, Nonces.Of(3));
        using HttpResponseMessage firstResponse = await host.Client.SendAsync(first);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);

        host.Restart();
        using HttpRequestMessage again = Relays.Ann.Signed(HttpMethod.Get, path, Relays.Start, Nonces.Of(3));
        using HttpResponseMessage againResponse = await host.Client.SendAsync(again);

        Assert.Equal(HttpStatusCode.Unauthorized, againResponse.StatusCode);
        Assert.Equal("unauthorized", await againResponse.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task SignedRequestToAMalformedKeyReturns400()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());

        using HttpRequestMessage request = Relays.Ann.Signed(
            HttpMethod.Get,
            "/mailboxes/abc",
            Relays.Start,
            Nonces.Of(1));
        using HttpResponseMessage response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static HttpRequestMessage Build(string failure, HttpMethod verb, string path)
    {
        DateTimeOffset now = Relays.Start;
        string nonce = Nonces.Of(1);
        switch (failure)
        {
            case "missing timestamp":
            case "missing nonce":
            case "missing signature":
                HttpRequestMessage missing = Relays.Ann.Signed(verb, path, now, nonce);
                missing.Headers.Remove(failure switch
                {
                    "missing timestamp" => "X-Verdict-Timestamp",
                    "missing nonce" => "X-Verdict-Nonce",
                    _ => "X-Verdict-Signature",
                });
                return missing;
            case "wrong key":
                return Relays.Bob.Signed(verb, path, now, nonce);
            case "other method":
                HttpMethod otherMethod = verb == HttpMethod.Get ? HttpMethod.Delete : HttpMethod.Get;
                return Relays.Ann.Signed(verb, path, now, nonce, signedMethod: otherMethod);
            case "other path":
                string otherPath = path.Replace(Relays.Ann.Mailbox, Relays.Bob.Mailbox, StringComparison.Ordinal);
                return Relays.Ann.Signed(verb, path, now, nonce, signedPath: otherPath);
            case "301 s early":
                return Relays.Ann.Signed(verb, path, now.AddSeconds(-301), nonce);
            case "301 s late":
                return Relays.Ann.Signed(verb, path, now.AddSeconds(301), nonce);
            case "nonce 15 bytes":
                return Relays.Ann.Signed(verb, path, now, Nonces.Of(1, 15));
            case "nonce 65 bytes":
                return Relays.Ann.Signed(verb, path, now, Nonces.Of(1, 65));
            case "nonce not base64url":
                return Relays.Ann.Signed(verb, path, now, "AAAAAAAAAAAAAAAAAAAAAA+/");
            case "signature not base64url":
                HttpRequestMessage badSignature = Relays.Ann.Signed(verb, path, now, nonce);
                badSignature.Headers.Remove("X-Verdict-Signature");
                badSignature.Headers.Add("X-Verdict-Signature", "!!!");
                return badSignature;
            case "timestamp not a number":
                HttpRequestMessage badTimestamp = Relays.Ann.Signed(verb, path, now, nonce);
                badTimestamp.Headers.Remove("X-Verdict-Timestamp");
                badTimestamp.Headers.Add("X-Verdict-Timestamp", "soon");
                return badTimestamp;
            case "reused nonce":
                return Relays.Ann.Signed(verb, path, now, Nonces.Of(9));
            default:
                throw new ArgumentOutOfRangeException(nameof(failure));
        }
    }
}
