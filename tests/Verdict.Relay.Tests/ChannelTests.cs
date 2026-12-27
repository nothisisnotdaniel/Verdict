using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Verdict.Relay.Tests;

/// <summary>Job 745, AC-1 to AC-6: the <c>context</c> channel, a second mailbox per key with its own messages,
/// signatures, nonces, quotas, fetch window and claim.</summary>
public sealed class ChannelTests
{
    private static readonly string AnnChannel = Relays.Ann.Mailbox + "/context";

    // AC-1
    [Fact]
    public async Task ChannelPostIsListedOnlyByTheChannelAndADefaultPostOnlyByTheDefault()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());

        string channelId = await Relays.PostedIdAsync(host.Client, AnnChannel, [7, 7]);
        string defaultId = await Relays.PostedIdAsync(host.Client, Relays.Ann.Mailbox, [1]);

        List<(string Id, DateTimeOffset ReceivedAt, byte[] Blob)> inDefault =
            await Relays.ListAsync(host, Relays.Ann, 1);
        List<(string Id, byte[] Blob)> inChannel = await ListChannelAsync(host, Relays.Ann, 2);
        Assert.Equal(defaultId, Assert.Single(inDefault).Id);
        Assert.Equal(new byte[] { 1 }, inDefault[0].Blob);
        Assert.Equal(channelId, Assert.Single(inChannel).Id);
        Assert.Equal(new byte[] { 7, 7 }, inChannel[0].Blob);
        Assert.Empty(await ListChannelAsync(host, Relays.Bob, 3));
    }

    // AC-1: the refusals of a default post, on the channel.
    [Fact]
    public async Task ChannelPostIsRefusedAsADefaultPostIs()
    {
        using TempFolder folder = new();
        using RelayHost host = new(
            folder, Relays.Clock(), Settings(("MaxBlobBytes", "4"), ("MailboxMaxMessages", "1")));

        using HttpResponseMessage empty = await Relays.PostAsync(host.Client, AnnChannel, []);
        using HttpResponseMessage tooLarge = await Relays.PostAsync(host.Client, AnnChannel, new byte[5]);
        using HttpRequestMessage text = new(HttpMethod.Post, "/mailboxes/" + AnnChannel);
        text.Content = new ByteArrayContent([1]);
        text.Content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        using HttpResponseMessage wrongType = await host.Client.SendAsync(text);
        using HttpResponseMessage first = await Relays.PostAsync(host.Client, AnnChannel, [1]);
        using HttpResponseMessage full = await Relays.PostAsync(host.Client, AnnChannel, [1]);

        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, wrongType.StatusCode);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, full.StatusCode);
        Assert.Equal("mailbox full", await full.Content.ReadAsStringAsync());
        Assert.Equal(1, Relays.CountMessages(host.DatabaseFile));
    }

    // AC-1: 507 when the relay is full.
    [Fact]
    public async Task ChannelPostToAFullRelayGets507()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock(), Settings(("MaxTotalBytes", "3")));

        using HttpResponseMessage refused = await Relays.PostAsync(host.Client, AnnChannel, new byte[4]);

        Assert.Equal(HttpStatusCode.InsufficientStorage, refused.StatusCode);
        Assert.Equal(0, Relays.CountMessages(host.DatabaseFile));
    }

    // AC-2
    [Fact]
    public async Task RequestSignedForTheOtherMailboxOfTheKeyGets401()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        string defaultPath = "/mailboxes/" + Relays.Ann.Mailbox;
        string channelPath = "/mailboxes/" + AnnChannel;
        string id = await Relays.PostedIdAsync(host.Client, AnnChannel, [1]);
        DateTimeOffset now = host.Clock.GetUtcNow();

        using HttpResponseMessage getChannel = await host.Client.SendAsync(
            Relays.Ann.Signed(HttpMethod.Get, channelPath, now, Nonces.Of(1), signedPath: defaultPath));
        using HttpResponseMessage getDefault = await host.Client.SendAsync(
            Relays.Ann.Signed(HttpMethod.Get, defaultPath, now, Nonces.Of(2), signedPath: channelPath));
        using HttpResponseMessage deleteChannel = await host.Client.SendAsync(Relays.Ann.Signed(
            HttpMethod.Delete, channelPath + "/messages/" + id, now, Nonces.Of(3),
            signedPath: defaultPath + "/messages/" + id));
        using HttpResponseMessage otherKey = await host.Client.SendAsync(
            Relays.Bob.Signed(HttpMethod.Get, channelPath, now, Nonces.Of(4)));

        foreach (HttpResponseMessage response in new[] { getChannel, getDefault, deleteChannel, otherKey })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("unauthorized", await response.Content.ReadAsStringAsync());
        }

        Assert.Equal(1, Relays.CountMessages(host.DatabaseFile));
        Assert.False(host.Store.IsClaimed(AnnChannel));
    }

    // AC-2: a channel nonce works once; nonces are kept per mailbox.
    [Fact]
    public async Task ReplayedChannelNonceGets401()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        string channelPath = "/mailboxes/" + AnnChannel;
        DateTimeOffset now = host.Clock.GetUtcNow();

        using HttpResponseMessage first = await host.Client.SendAsync(
            Relays.Ann.Signed(HttpMethod.Get, channelPath, now, Nonces.Of(1)));
        using HttpResponseMessage replay = await host.Client.SendAsync(
            Relays.Ann.Signed(HttpMethod.Get, channelPath, now, Nonces.Of(1)));
        using HttpResponseMessage sameNonceOnDefault = await host.Client.SendAsync(
            Relays.Ann.Signed(HttpMethod.Get, "/mailboxes/" + Relays.Ann.Mailbox, now, Nonces.Of(1)));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        Assert.Equal("unauthorized", await replay.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, sameNonceOnDefault.StatusCode);
    }

    // AC-3
    [Fact]
    public async Task DeleteTakesAMessageOnlyFromItsOwnMailbox()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        string channelId = await Relays.PostedIdAsync(host.Client, AnnChannel, [7]);
        string defaultId = await Relays.PostedIdAsync(host.Client, Relays.Ann.Mailbox, [1]);
        string defaultPath = "/mailboxes/" + Relays.Ann.Mailbox + "/messages/";
        string channelPath = "/mailboxes/" + AnnChannel + "/messages/";
        DateTimeOffset now = host.Clock.GetUtcNow();

        using HttpResponseMessage channelIdOnDefault = await host.Client.SendAsync(
            Relays.Ann.Signed(HttpMethod.Delete, defaultPath + channelId, now, Nonces.Of(1)));
        using HttpResponseMessage defaultIdOnChannel = await host.Client.SendAsync(
            Relays.Ann.Signed(HttpMethod.Delete, channelPath + defaultId, now, Nonces.Of(2)));
        Assert.Equal(HttpStatusCode.NotFound, channelIdOnDefault.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, defaultIdOnChannel.StatusCode);
        Assert.Equal(2, Relays.CountMessages(host.DatabaseFile));

        using HttpResponseMessage deleted = await host.Client.SendAsync(
            Relays.Ann.Signed(HttpMethod.Delete, channelPath + channelId, now, Nonces.Of(3)));

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty(await ListChannelAsync(host, Relays.Ann, 4));
        Assert.Equal(defaultId, Assert.Single(await Relays.ListAsync(host, Relays.Ann, 5)).Id);
    }

    // AC-4: the message count quota.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FullMailboxByCountDoesNotLimitTheOtherMailboxOfTheKey(bool defaultIsFull)
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock(), Settings(("MailboxMaxMessages", "2")));
        string full = defaultIsFull ? Relays.Ann.Mailbox : AnnChannel;
        string other = defaultIsFull ? AnnChannel : Relays.Ann.Mailbox;
        await Relays.PostedIdAsync(host.Client, full, [1]);
        await Relays.PostedIdAsync(host.Client, full, [1]);

        using HttpResponseMessage refused = await Relays.PostAsync(host.Client, full, [1]);
        using HttpResponseMessage taken = await Relays.PostAsync(host.Client, other, [1]);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Created, taken.StatusCode);
    }

    // AC-4: the byte quota.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FullMailboxByBytesDoesNotLimitTheOtherMailboxOfTheKey(bool defaultIsFull)
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock(), Settings(("MailboxMaxBytes", "10")));
        string full = defaultIsFull ? Relays.Ann.Mailbox : AnnChannel;
        string other = defaultIsFull ? AnnChannel : Relays.Ann.Mailbox;
        await Relays.PostedIdAsync(host.Client, full, new byte[10]);

        using HttpResponseMessage refused = await Relays.PostAsync(host.Client, full, [1]);
        using HttpResponseMessage taken = await Relays.PostAsync(host.Client, other, new byte[10]);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Created, taken.StatusCode);
    }

    // AC-4: the fetch window of 100 is per mailbox.
    [Fact]
    public async Task ChannelFetchReturnsItsOwnOldest100WhileTheDefaultHolds100()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        for (int i = 0; i < 100; i++)
        {
            Add(host, Relays.Ann.Mailbox, [200], Relays.Start);
        }

        for (int i = 0; i < 101; i++)
        {
            Add(host, AnnChannel, [(byte)i], Relays.Start + TimeSpan.FromSeconds(i));
        }

        List<(string Id, byte[] Blob)> listed = await ListChannelAsync(host, Relays.Ann, 1);

        Assert.Equal(Enumerable.Range(0, 100).Select(i => (byte)i), listed.Select(message => message.Blob[0]));
        Assert.All(listed, message => Assert.Single(message.Blob));
    }

    // AC-5
    [Fact]
    public async Task SignedGetOfTheDefaultLeavesTheChannelUnclaimedAndItsMessagesArePurgedAsUnclaimed()
    {
        using TempFolder folder = new();
        using RelayHost host = new(
            folder, Relays.Clock(), Settings(("RetentionDays", "10"), ("UnclaimedRetentionDays", "1")));
        Wait.Until(() => host.Store.PurgeCount == 1, "the purge at start");
        await Relays.PostedIdAsync(host.Client, AnnChannel, new byte[5]);
        string defaultId = await Relays.PostedIdAsync(host.Client, Relays.Ann.Mailbox, new byte[3]);
        Assert.Equal(8, host.Store.UnclaimedBytes);

        await Relays.ListAsync(host, Relays.Ann, 1);

        Assert.True(host.Store.IsClaimed(Relays.Ann.Mailbox));
        Assert.False(host.Store.IsClaimed(AnnChannel));
        Assert.Equal(5, host.Store.UnclaimedBytes);

        int purges = host.Store.PurgeCount;
        host.Clock.Advance(TimeSpan.FromHours(24) + TimeSpan.FromMilliseconds(1));
        Wait.Until(() => host.Store.PurgeCount > purges, "the purge after 24 h");

        Assert.Empty(await ListChannelAsync(host, Relays.Ann, 2));
        Assert.Equal(defaultId, Assert.Single(await Relays.ListAsync(host, Relays.Ann, 3)).Id);
        Assert.Equal(1, Relays.CountMessages(host.DatabaseFile));
    }

    // AC-5
    [Fact]
    public async Task SignedChannelGetClaimsTheChannelOnly()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        await Relays.PostedIdAsync(host.Client, AnnChannel, new byte[5]);
        await Relays.PostedIdAsync(host.Client, Relays.Ann.Mailbox, new byte[3]);

        await ListChannelAsync(host, Relays.Ann, 1);

        Assert.True(host.Store.IsClaimed(AnnChannel));
        Assert.False(host.Store.IsClaimed(Relays.Ann.Mailbox));
        Assert.Equal(3, host.Store.UnclaimedBytes);
    }

    // AC-6
    [Theory]
    [InlineData("/other")]
    [InlineData("/other/messages/x")]
    [InlineData("/Context")]
    [InlineData("/context/extra")]
    public async Task UnknownChannelIs404ForEveryMethodAndStoresNothing(string rest)
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        string path = "/mailboxes/" + Relays.Ann.Mailbox + rest;
        DateTimeOffset now = host.Clock.GetUtcNow();
        int nonce = 0;

        foreach (HttpMethod method in new[]
            { HttpMethod.Get, HttpMethod.Post, HttpMethod.Delete, HttpMethod.Put, HttpMethod.Patch, HttpMethod.Head })
        {
            nonce++;
            using HttpRequestMessage request = Relays.Ann.Signed(method, path, now, Nonces.Of(nonce));
            if (method == HttpMethod.Post || method == HttpMethod.Put || method == HttpMethod.Patch)
            {
                request.Content = new ByteArrayContent([1]);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            }

            using HttpResponseMessage response = await host.Client.SendAsync(request);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        Assert.Equal(0, Relays.CountMessages(host.DatabaseFile));
        Assert.Equal(0, Relays.CountNonces(host.DatabaseFile));
        Assert.Equal(0, Relays.CountClaims(host.DatabaseFile));
    }

    // AC-6
    [Theory]
    [InlineData("short")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    public async Task MalformedKeyOnTheChannelGets400(string key)
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        string path = "/mailboxes/" + key + "/context";

        using HttpResponseMessage post = await Relays.PostAsync(host.Client, key + "/context", [1]);
        using HttpResponseMessage get = await host.Client.SendAsync(
            Relays.Ann.Signed(HttpMethod.Get, path, host.Clock.GetUtcNow(), Nonces.Of(1)));
        using HttpResponseMessage delete = await host.Client.SendAsync(
            Relays.Ann.Signed(HttpMethod.Delete, path + "/messages/x", host.Clock.GetUtcNow(), Nonces.Of(2)));

        Assert.Equal(HttpStatusCode.BadRequest, post.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, get.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, delete.StatusCode);
        Assert.Equal(0, Relays.CountMessages(host.DatabaseFile));
    }

    // AC-6: channel and default requests share the client's per-minute limit.
    [Fact]
    public async Task ChannelRequestsCountInTheClientRateLimit()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock(), Settings(("RequestsPerMinute", "3")));

        using HttpResponseMessage first = await Relays.PostAsync(host.Client, AnnChannel, [1]);
        using HttpResponseMessage second = await Relays.PostAsync(host.Client, Relays.Ann.Mailbox, [1]);
        using HttpResponseMessage third = await host.Client.SendAsync(Relays.Ann.Signed(
            HttpMethod.Get, "/mailboxes/" + AnnChannel, host.Clock.GetUtcNow(), Nonces.Of(1)));
        using HttpResponseMessage fourth = await Relays.PostAsync(host.Client, AnnChannel, [1]);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(HttpStatusCode.OK, third.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, fourth.StatusCode);
        Assert.Equal("too many requests", await fourth.Content.ReadAsStringAsync());
        Assert.Equal(2, Relays.CountMessages(host.DatabaseFile));
    }

    /// <summary>A signed GET of the key's channel; asserts 200 and returns (id, blob) in order.</summary>
    private static async Task<List<(string Id, byte[] Blob)>> ListChannelAsync(RelayHost host, TestKey key, int nonce)
    {
        string path = "/mailboxes/" + key.Mailbox + "/context";
        using HttpRequestMessage request = key.Signed(HttpMethod.Get, path, host.Clock.GetUtcNow(), Nonces.Of(nonce));
        using HttpResponseMessage response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.EnumerateArray()
            .Select(item => (
                item.GetProperty("id").GetString()!,
                Convert.FromBase64String(item.GetProperty("blob").GetString()!)))
            .ToList();
    }

    private static Dictionary<string, string?> Settings(params (string Name, string Value)[] values)
    {
        Dictionary<string, string?> settings = new(StringComparer.Ordinal);
        foreach ((string name, string value) in values)
        {
            settings["Relay:" + name] = value;
        }

        return settings;
    }

    private static void Add(RelayHost host, string mailbox, byte[] blob, DateTimeOffset receivedAt)
    {
        Assert.NotNull(host.Store.TryAdd(
            mailbox,
            blob,
            null,
            receivedAt,
            DateTimeOffset.MinValue,
            int.MaxValue,
            long.MaxValue,
            long.MaxValue,
            long.MaxValue,
            long.MaxValue,
            out _));
    }
}
