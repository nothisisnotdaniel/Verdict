using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Verdict.Core.Relay;
using Verdict.Tests.Shared;

namespace Verdict.Core.Tests.Relay;

/// <summary>AC-9: the client signs as the relay expects, uses its relay URL, and refuses oversized blobs.</summary>
public sealed class RelayClientTests
{
    private static readonly TestRelaySigner Ann = new(1);
    private static readonly TestRelaySigner Bob = new(2);

    [Fact]
    public async Task ClientPostsFetchesAndDeletesAgainstTheRealRelay()
    {
        string folder = Path.Combine(Path.GetTempPath(), "verdict-core-relay-tests", Guid.NewGuid().ToString("N"));
        try
        {
            FakeTimeProvider clock = new(Requests.Start);
            using (WebApplicationFactory<global::Verdict.Relay.Program> relay = Relay(folder, clock))
            {
                using HttpClient http = relay.CreateClient();
                RelayClient bobs = new(http, http.BaseAddress!, Bob, clock, new FakeNonceSource());
                RelayClient anns = new(http, http.BaseAddress!, Ann, clock, new FakeNonceSource());
                byte[] blob = Encoding.UTF8.GetBytes("sealed for Ann");

                RelayPostResult posted = await bobs.PostAsync(Ann.PublicKey, blob, CancellationToken.None);
                IReadOnlyList<RelayMessage> fetched = await anns.FetchAsync(CancellationToken.None);
                bool deleted = await anns.DeleteAsync(fetched[0].Id, CancellationToken.None);
                bool deletedAgain = await anns.DeleteAsync(fetched[0].Id, CancellationToken.None);
                IReadOnlyList<RelayMessage> empty = await anns.FetchAsync(CancellationToken.None);
                IReadOnlyList<RelayMessage> bobsOwn = await bobs.FetchAsync(CancellationToken.None);

                Assert.Equal(RelayPostOutcome.Delivered, posted.Outcome);
                Assert.Equal(201, posted.StatusCode);
                RelayMessage message = Assert.Single(fetched);
                Assert.Equal(posted.MessageId, message.Id);
                Assert.Equal(blob, message.Blob);
                Assert.Equal(Requests.Start, message.ReceivedAt);
                Assert.True(deleted);
                Assert.False(deletedAgain);
                Assert.Empty(empty);
                Assert.Empty(bobsOwn);
            }
        }
        finally
        {
            // The relay factory and its HttpClient are disposed above, so the host has let go of relay.db.
            TempFolders.Delete(folder);
        }

        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task SignedRequestsCarryTimestampNonceAndAnEd25519SignatureOverMethodAndPath()
    {
        FakeTimeProvider clock = new(Requests.Start);
        FakeHttpHandler handler = new(request => request.Method == HttpMethod.Get
            ? FakeHttpHandler.Status(HttpStatusCode.OK, "[]")
            : FakeHttpHandler.Status(HttpStatusCode.NoContent));
        using HttpClient http = new(handler);
        RelayClient client = new(http, new Uri("https://relay.example:8443/base"), Ann, clock, new FakeNonceSource());

        await client.FetchAsync(CancellationToken.None);
        await client.DeleteAsync("msg-1", CancellationToken.None);

        string mailbox = Base64Url.EncodeToString(Ann.PublicKey);
        RecordedRequest get = handler.Requests[0];
        RecordedRequest delete = handler.Requests[1];
        Assert.Equal(new Uri("https://relay.example:8443/base/mailboxes/" + mailbox), get.Uri);
        Assert.Equal(new Uri("https://relay.example:8443/base/mailboxes/" + mailbox + "/messages/msg-1"), delete.Uri);
        AssertSigned(get, "GET", "/base/mailboxes/" + mailbox);
        AssertSigned(delete, "DELETE", "/base/mailboxes/" + mailbox + "/messages/msg-1");
        Assert.NotEqual(get.Headers["X-Verdict-Nonce"], delete.Headers["X-Verdict-Nonce"]);
    }

    [Fact]
    public async Task PostGoesToTheRecipientsMailboxOnTheGivenRelayAsOctetStream()
    {
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.Created, """{"id":"abc"}"""));
        using HttpClient http = new(handler);
        RelayClient client = Client(http, "http://relay.lan:5480/");

        RelayPostResult result = await client.PostAsync(Bob.PublicKey, [1, 2, 3], CancellationToken.None);

        RecordedRequest post = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, post.Method);
        Assert.Equal(new Uri("http://relay.lan:5480/mailboxes/" + Base64Url.EncodeToString(Bob.PublicKey)), post.Uri);
        Assert.Equal([1, 2, 3], post.Body);
        Assert.Equal("application/octet-stream", post.ContentType);
        Assert.False(post.Headers.ContainsKey("X-Verdict-Signature"));
        Assert.Equal("abc", result.MessageId);
    }

    [Fact]
    public async Task BlobOver65536BytesIsRejectedWithoutARequest()
    {
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.Created, """{"id":"abc"}"""));
        using HttpClient http = new(handler);
        RelayClient client = Client(http, "http://relay.lan/");

        RelayPostResult result = await client.PostAsync(Bob.PublicKey, new byte[65537], CancellationToken.None);

        Assert.Equal(RelayPostOutcome.Rejected, result.Outcome);
        Assert.Null(result.StatusCode);
        Assert.Equal(0, handler.Count);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""[{"id":"a b","receivedAt":"2026-12-15T09:00:00Z","blob":"AQ=="}]""")]
    [InlineData("""[{"id":"a","receivedAt":"yesterday","blob":"AQ=="}]""")]
    [InlineData("""[{"id":"a","receivedAt":"2026-12-15T09:00:00Z","blob":"not base64"}]""")]
    [InlineData("""[{"id":"a","receivedAt":"2026-12-15T09:00:00Z"}]""")]
    [InlineData("not json")]
    public async Task FetchRefusesAnAnswerOutsideTheSchema(string body)
    {
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.OK, body));
        using HttpClient http = new(handler);
        RelayClient client = Client(http, "http://relay.lan/");

        await Assert.ThrowsAsync<RelayException>(() => client.FetchAsync(CancellationToken.None));
    }

    [Fact]
    public async Task FetchRefusesAnAnswerOverTheSizeCap()
    {
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(
            HttpStatusCode.OK,
            "[" + new string(' ', RelayClient.MaxResponseBytes) + "]"));
        using HttpClient http = new(handler);
        RelayClient client = Client(http, "http://relay.lan/");

        await Assert.ThrowsAsync<RelayException>(() => client.FetchAsync(CancellationToken.None));
    }

    // Job 745 AC-7: a channel client round-trips against the real relay, and a default client of the same key sees
    // none of it (and the reverse).
    [Fact]
    public async Task ChannelClientPostsFetchesAndDeletesOnItsChannelAgainstTheRealRelay()
    {
        string folder = Path.Combine(Path.GetTempPath(), "verdict-core-relay-tests", Guid.NewGuid().ToString("N"));
        try
        {
            FakeTimeProvider clock = new(Requests.Start);
            using (WebApplicationFactory<global::Verdict.Relay.Program> relay = Relay(folder, clock))
            {
                using HttpClient http = relay.CreateClient();
                FakeNonceSource nonces = new();
                Uri url = http.BaseAddress!;
                RelayClient bobsChannel = new(http, url, Bob, clock, nonces, RelayClient.ContextChannel);
                RelayClient annsChannel = new(http, url, Ann, clock, nonces, RelayClient.ContextChannel);
                RelayClient annsDefault = new(http, url, Ann, clock, nonces);
                RelayClient bobsDefault = new(http, url, Bob, clock, nonces, null);
                byte[] forContext = Encoding.UTF8.GetBytes("sealed for Ann's Context");
                byte[] forVerdict = Encoding.UTF8.GetBytes("sealed for Ann's Verdict");

                RelayPostResult posted = await bobsChannel.PostAsync(Ann.PublicKey, forContext, CancellationToken.None);
                RelayPostResult plain = await bobsDefault.PostAsync(Ann.PublicKey, forVerdict, CancellationToken.None);
                IReadOnlyList<RelayMessage> onDefault = await annsDefault.FetchAsync(CancellationToken.None);
                IReadOnlyList<RelayMessage> onChannel = await annsChannel.FetchAsync(CancellationToken.None);
                bool wrongMailbox = await annsDefault.DeleteAsync(posted.MessageId!, CancellationToken.None);
                bool deleted = await annsChannel.DeleteAsync(posted.MessageId!, CancellationToken.None);
                IReadOnlyList<RelayMessage> channelAfter = await annsChannel.FetchAsync(CancellationToken.None);
                IReadOnlyList<RelayMessage> defaultAfter = await annsDefault.FetchAsync(CancellationToken.None);

                Assert.Equal(RelayPostOutcome.Delivered, posted.Outcome);
                Assert.Equal(201, posted.StatusCode);
                Assert.Equal(RelayPostOutcome.Delivered, plain.Outcome);
                RelayMessage message = Assert.Single(onChannel);
                Assert.Equal(posted.MessageId, message.Id);
                Assert.Equal(forContext, message.Blob);
                Assert.Equal(plain.MessageId, Assert.Single(onDefault).Id);
                Assert.Equal(forVerdict, onDefault[0].Blob);
                Assert.False(wrongMailbox);
                Assert.True(deleted);
                Assert.Empty(channelAfter);
                Assert.Equal(plain.MessageId, Assert.Single(defaultAfter).Id);
                Assert.Equal(RelayClient.ContextChannel, annsChannel.Channel);
                Assert.Null(annsDefault.Channel);
            }
        }
        finally
        {
            TempFolders.Delete(folder);
        }
    }

    // Job 745 AC-7: the channel is part of each path, and of the signed text.
    [Fact]
    public async Task ChannelClientUsesAndSignsTheChannelPath()
    {
        FakeTimeProvider clock = new(Requests.Start);
        FakeHttpHandler handler = new(request => request.Method == HttpMethod.Get
            ? FakeHttpHandler.Status(HttpStatusCode.OK, "[]")
            : request.Method == HttpMethod.Post
                ? FakeHttpHandler.Status(HttpStatusCode.Created, """{"id":"abc"}""")
                : FakeHttpHandler.Status(HttpStatusCode.NoContent));
        using HttpClient http = new(handler);
        RelayClient client = new(
            http, new Uri("https://relay.example:8443/base"), Ann, clock, new FakeNonceSource(), "context");

        await client.PostAsync(Bob.PublicKey, [1, 2, 3], CancellationToken.None);
        await client.FetchAsync(CancellationToken.None);
        await client.DeleteAsync("msg-1", CancellationToken.None);

        string own = "/base/mailboxes/" + Base64Url.EncodeToString(Ann.PublicKey) + "/context";
        RecordedRequest post = handler.Requests[0];
        RecordedRequest get = handler.Requests[1];
        RecordedRequest delete = handler.Requests[2];
        Assert.Equal(HttpMethod.Post, post.Method);
        Assert.Equal(
            "/base/mailboxes/" + Base64Url.EncodeToString(Bob.PublicKey) + "/context", post.Uri.AbsolutePath);
        Assert.False(post.Headers.ContainsKey("X-Verdict-Signature"));
        Assert.Equal(own, get.Uri.AbsolutePath);
        Assert.Equal(own + "/messages/msg-1", delete.Uri.AbsolutePath);
        AssertSigned(get, "GET", own);
        AssertSigned(delete, "DELETE", own + "/messages/msg-1");
    }

    // Job 745 AC-7: no channel, or null, sends exactly the requests of before.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClientWithoutAChannelSendsTheDefaultPaths(bool nullChannel)
    {
        FakeTimeProvider clock = new(Requests.Start);
        FakeHttpHandler handler = new(request => request.Method == HttpMethod.Get
            ? FakeHttpHandler.Status(HttpStatusCode.OK, "[]")
            : request.Method == HttpMethod.Post
                ? FakeHttpHandler.Status(HttpStatusCode.Created, """{"id":"abc"}""")
                : FakeHttpHandler.Status(HttpStatusCode.NoContent));
        using HttpClient http = new(handler);
        Uri url = new("http://relay.lan:5480/");
        RelayClient client = nullChannel
            ? new RelayClient(http, url, Ann, clock, new FakeNonceSource(), null)
            : new RelayClient(http, url, Ann, clock, new FakeNonceSource());

        await client.PostAsync(Bob.PublicKey, [1], CancellationToken.None);
        await client.FetchAsync(CancellationToken.None);
        await client.DeleteAsync("msg-1", CancellationToken.None);

        string own = "/mailboxes/" + Base64Url.EncodeToString(Ann.PublicKey);
        List<RecordedRequest> requests = handler.Requests;
        Assert.Equal("/mailboxes/" + Base64Url.EncodeToString(Bob.PublicKey), requests[0].Uri.AbsolutePath);
        Assert.Equal(own, requests[1].Uri.AbsolutePath);
        Assert.Equal(own + "/messages/msg-1", requests[2].Uri.AbsolutePath);
        AssertSigned(requests[1], "GET", own);
        AssertSigned(requests[2], "DELETE", own + "/messages/msg-1");
        Assert.Null(client.Channel);
    }

    // Job 745 AC-7
    [Theory]
    [InlineData("")]
    [InlineData("Context")]
    [InlineData("other")]
    [InlineData("context/")]
    [InlineData("../context")]
    public void UnknownChannelTextIsRefusedInTheConstructor(string channel)
    {
        using HttpClient http = new(new FakeHttpHandler(_ => FakeHttpHandler.Status(HttpStatusCode.OK, "[]")));
        FakeTimeProvider clock = new(Requests.Start);

        ArgumentException error = Assert.Throws<ArgumentException>(() => new RelayClient(
            http, new Uri("http://relay.lan/"), Ann, clock, new FakeNonceSource(), channel));

        Assert.Equal("channel", error.ParamName);
    }

    // Job 745 AC-8: a relay that does not know the channel yet answers 404; the post is tried again later.
    [Fact]
    public async Task ChannelPostAnsweredWith404IsRetried()
    {
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.NotFound));
        using HttpClient http = new(handler);
        FakeTimeProvider clock = new(Requests.Start);
        RelayClient client = new(
            http, new Uri("http://relay.lan/"), Ann, clock, new FakeNonceSource(), RelayClient.ContextChannel);

        RelayPostResult result = await client.PostAsync(Bob.PublicKey, [1, 2, 3], CancellationToken.None);

        RecordedRequest post = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, post.Method);
        Assert.Equal("/mailboxes/" + Base64Url.EncodeToString(Bob.PublicKey) + "/context", post.Uri.AbsolutePath);
        Assert.Equal(RelayPostOutcome.Retry, result.Outcome);
        Assert.Equal(404, result.StatusCode);
        Assert.Null(result.MessageId);
    }

    private static RelayClient Client(HttpClient http, string relayUrl)
    {
        FakeTimeProvider clock = new(Requests.Start);
        return new RelayClient(http, new Uri(relayUrl), Ann, clock, new FakeNonceSource());
    }

    private static void AssertSigned(RecordedRequest request, string method, string path)
    {
        long timestamp = long.Parse(request.Headers["X-Verdict-Timestamp"], CultureInfo.InvariantCulture);
        string nonce = request.Headers["X-Verdict-Nonce"];
        byte[] signature = Base64Url.DecodeFromChars(request.Headers["X-Verdict-Signature"]);
        string text = $"verdict-relay-v1\n{method}\n{path}\n{timestamp}\n{nonce}";
        Assert.Equal(Requests.Start.ToUnixTimeSeconds(), timestamp);
        Assert.Equal(16, Base64Url.DecodeFromChars(nonce).Length);
        Assert.True(Ann.Verifies(Encoding.UTF8.GetBytes(text), signature));
    }

    private static WebApplicationFactory<global::Verdict.Relay.Program> Relay(string folder, FakeTimeProvider clock)
    {
        return new WebApplicationFactory<global::Verdict.Relay.Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Relay:DataFolder", folder);
            builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(clock));
        });
    }
}
