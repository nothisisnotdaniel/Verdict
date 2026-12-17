using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Verdict.Relay.Tests.Updates;

namespace Verdict.Relay.Tests;

/// <summary>The invite endpoints (docs/relay.md, "Invites"): a card kept under a random id for 60 minutes and handed
/// out once.</summary>
public sealed class InviteTests : IDisposable
{
    private const string OtherIp = "198.51.100.7";

    private static readonly byte[] Card = "verdict-peer-v1.QW5u.c2lnbg.c2VhbA.Y2hlY2s"u8.ToArray();

    private readonly TempFolder folder = new();

    public void Dispose()
    {
        folder.Dispose();
    }

    // AC-1
    [Fact]
    public async Task Post_StoresTheCard_AndATakeReturnsItOnce()
    {
        using RelayHost host = new(folder, Relays.Clock());

        using HttpResponseMessage posted = await PutAsync(host.Client, Id(1), Card);
        using HttpResponseMessage taken = await TakeAsync(host.Client, Id(1));
        using HttpResponseMessage again = await TakeAsync(host.Client, Id(1));

        Assert.Equal(HttpStatusCode.Created, posted.StatusCode);
        Assert.Equal(HttpStatusCode.OK, taken.StatusCode);
        Assert.Equal("application/octet-stream", taken.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Card, await taken.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal("not found", await again.Content.ReadAsStringAsync());
        Assert.Equal(0, host.Store.InviteCount);
    }

    // AC-1: the largest card and the smallest.
    [Theory]
    [InlineData(1)]
    [InlineData(512)]
    public async Task Post_TakesFromOneTo512Bytes(int size)
    {
        using RelayHost host = new(folder, Relays.Clock());
        byte[] card = Bytes(size);

        using HttpResponseMessage posted = await PutAsync(host.Client, Id(1), card);
        using HttpResponseMessage taken = await TakeAsync(host.Client, Id(1));

        Assert.Equal(HttpStatusCode.Created, posted.StatusCode);
        Assert.Equal(card, await taken.Content.ReadAsByteArrayAsync());
    }

    // AC-1: an id that is not canonical base64url of 16 bytes.
    [Theory]
    [InlineData("AAAAAAAAAAAAAAAAAAAAA")] // 21 characters
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAA")] // 23 characters
    [InlineData("AAAAAAAAAAAAAAAAAAAAAB")] // 22 characters, not canonical (spare bits set)
    [InlineData("AAAAAAAAAAAAAAAAAAAA+A")] // not the URL alphabet
    [InlineData("AAAAAAAAAAAAAAAAAAAAA=")]
    public async Task Post_WithABadId_Is400(string id)
    {
        using RelayHost host = new(folder, Relays.Clock());

        using HttpResponseMessage posted = await PutAsync(host.Client, Uri.EscapeDataString(id), Card);

        Assert.Equal(HttpStatusCode.BadRequest, posted.StatusCode);
        Assert.Equal("bad request", await posted.Content.ReadAsStringAsync());
        Assert.Equal(0, host.Store.InviteCount);
    }

    // AC-1
    [Theory]
    [InlineData("text/plain")]
    [InlineData("application/json")]
    [InlineData(null)]
    public async Task Post_WithAnotherContentType_Is415(string? contentType)
    {
        using RelayHost host = new(folder, Relays.Clock());

        using HttpResponseMessage posted = await PutAsync(host.Client, Id(1), Card, contentType: contentType);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, posted.StatusCode);
        Assert.Equal("unsupported media type", await posted.Content.ReadAsStringAsync());
        Assert.Equal(0, host.Store.InviteCount);
    }

    // AC-1: a declared length over 512 and a chunked body over 512.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Post_Over512Bytes_Is413(bool chunked)
    {
        using RelayHost host = new(folder, Relays.Clock());

        using HttpResponseMessage posted = await PutAsync(host.Client, Id(1), Bytes(513), chunked: chunked);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, posted.StatusCode);
        Assert.Equal("too large", await posted.Content.ReadAsStringAsync());
        Assert.Equal(0, host.Store.InviteCount);
    }

    // AC-1
    [Fact]
    public async Task Post_WithAnEmptyBody_Is400()
    {
        using RelayHost host = new(folder, Relays.Clock());

        using HttpResponseMessage posted = await PutAsync(host.Client, Id(1), []);

        Assert.Equal(HttpStatusCode.BadRequest, posted.StatusCode);
        Assert.Equal("bad request", await posted.Content.ReadAsStringAsync());
        Assert.Equal(0, host.Store.InviteCount);
    }

    // AC-1: MaxInvites unexpired invites, whoever stored them.
    [Fact]
    public async Task Post_WhenTheRelayHoldsMaxInvites_Is507()
    {
        using RelayHost host = new(folder, Relays.Clock(), Caps(maxInvites: 2, clientMaxInvites: 20));
        using HttpResponseMessage first = await PutAsync(host.Client, Id(1), Card);
        using HttpResponseMessage second = await PutAsync(host.Client, Id(2), Card, OtherIp);

        using HttpResponseMessage third = await PutAsync(host.Client, Id(3), Card, "192.0.2.99");

        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(HttpStatusCode.InsufficientStorage, third.StatusCode);
        Assert.Equal("relay full", await third.Content.ReadAsStringAsync());
        Assert.Equal(2, host.Store.InviteCount);
    }

    // AC-1: ClientMaxInvites of one client; another client still posts.
    [Fact]
    public async Task Post_WhenTheClientHoldsClientMaxInvites_Is429ForThatClientOnly()
    {
        using RelayHost host = new(folder, Relays.Clock(), Caps(maxInvites: 1000, clientMaxInvites: 2));
        using HttpResponseMessage first = await PutAsync(host.Client, Id(1), Card);
        using HttpResponseMessage second = await PutAsync(host.Client, Id(2), Card);

        using HttpResponseMessage third = await PutAsync(host.Client, Id(3), Card);
        using HttpResponseMessage other = await PutAsync(host.Client, Id(3), Card, OtherIp);

        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Equal("client full", await third.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, other.StatusCode);
        Assert.Equal(3, host.Store.InviteCount);
    }

    // AC-1: a taken invite frees the client's share.
    [Fact]
    public async Task Post_AfterATake_FitsAgain()
    {
        using RelayHost host = new(folder, Relays.Clock(), Caps(maxInvites: 1, clientMaxInvites: 1));
        using HttpResponseMessage first = await PutAsync(host.Client, Id(1), Card);
        using HttpResponseMessage taken = await TakeAsync(host.Client, Id(1));

        using HttpResponseMessage second = await PutAsync(host.Client, Id(2), Card);

        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
    }

    // AC-1: the stored card stays as it was.
    [Fact]
    public async Task Post_ToAnIdThatExists_Is409AndKeepsTheStoredCard()
    {
        using RelayHost host = new(folder, Relays.Clock());
        using HttpResponseMessage first = await PutAsync(host.Client, Id(1), Card);

        using HttpResponseMessage second = await PutAsync(host.Client, Id(1), Bytes(40), OtherIp);
        using HttpResponseMessage taken = await TakeAsync(host.Client, Id(1));

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("conflict", await second.Content.ReadAsStringAsync());
        Assert.Equal(Card, await taken.Content.ReadAsByteArrayAsync());
    }

    // AC-1: each check wins over every later one.
    [Fact]
    public async Task Post_ChecksInTheDocumentedOrder()
    {
        using RelayHost host = new(folder, Relays.Clock(), Caps(maxInvites: 1, clientMaxInvites: 1));
        using HttpResponseMessage stored = await PutAsync(host.Client, Id(1), Card);
        Assert.Equal(HttpStatusCode.Created, stored.StatusCode);

        // From here the relay is full, the client is full and id 1 exists.
        using HttpResponseMessage badId = await PutAsync(host.Client, "short", Bytes(513), contentType: "text/plain");
        using HttpResponseMessage badType = await PutAsync(host.Client, Id(1), Bytes(513), contentType: "text/plain");
        using HttpResponseMessage tooLarge = await PutAsync(host.Client, Id(1), Bytes(513));
        using HttpResponseMessage empty = await PutAsync(host.Client, Id(1), []);
        using HttpResponseMessage relayFull = await PutAsync(host.Client, Id(1), Card);

        Assert.Equal(HttpStatusCode.BadRequest, badId.StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, badType.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal(HttpStatusCode.InsufficientStorage, relayFull.StatusCode);
        Assert.Equal(1, host.Store.InviteCount);
    }

    // AC-1: client full wins over an id that exists.
    [Fact]
    public async Task Post_ClientFullWinsOverConflict()
    {
        using RelayHost host = new(folder, Relays.Clock(), Caps(maxInvites: 1000, clientMaxInvites: 1));
        using HttpResponseMessage stored = await PutAsync(host.Client, Id(1), Card);

        using HttpResponseMessage clientFull = await PutAsync(host.Client, Id(1), Card);
        using HttpResponseMessage conflict = await PutAsync(host.Client, Id(1), Card, OtherIp);

        Assert.Equal("client full", await clientFull.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
    }

    // AC-1: the row holds the hashed sender, never the client's address; invites count for no byte quota.
    [Fact]
    public async Task Post_StoresTheHashedSender_AndNoMessageBytes()
    {
        using RelayHost host = new(folder, Relays.Clock());

        using HttpResponseMessage posted = await PutAsync(host.Client, Id(1), Card);

        string sender = Relays.InviteSender(host.DatabaseFile);
        Assert.Equal(43, sender.Length);
        Assert.DoesNotContain(RelayHost.DefaultClientIp, sender, StringComparison.Ordinal);
        Assert.Equal(0, host.Store.TotalBytes);
        Assert.Equal(0, Relays.CountMessages(host.DatabaseFile));
    }

    // AC-2: the take deletes the row with the answer, so one of many gets the card.
    [Fact]
    public async Task Take_InParallel_GivesTheCardToExactlyOne()
    {
        using RelayHost host = new(folder, Relays.Clock());
        using HttpResponseMessage posted = await PutAsync(host.Client, Id(1), Card);

        HttpResponseMessage[] answers = await Task.WhenAll(
            Enumerable.Range(0, 20).Select(_ => Task.Run(() => TakeAsync(host.Client, Id(1)))));

        try
        {
            Assert.Single(answers, answer => answer.StatusCode == HttpStatusCode.OK);
            Assert.Equal(19, answers.Count(answer => answer.StatusCode == HttpStatusCode.NotFound));
            HttpResponseMessage winner = answers.Single(answer => answer.StatusCode == HttpStatusCode.OK);
            Assert.Equal(Card, await winner.Content.ReadAsByteArrayAsync());
        }
        finally
        {
            foreach (HttpResponseMessage answer in answers)
            {
                answer.Dispose();
            }
        }
    }

    // AC-2: unknown, taken, expired and malformed ids are told apart by nothing.
    [Fact]
    public async Task Take_OfAnUnknownTakenExpiredOrMalformedId_IsTheSame404()
    {
        FakeTimeProvider clock = Relays.Clock();
        using RelayHost host = new(folder, clock);
        using HttpResponseMessage postedTaken = await PutAsync(host.Client, Id(1), Card);
        using HttpResponseMessage postedExpired = await PutAsync(host.Client, Id(2), Card);
        using HttpResponseMessage first = await TakeAsync(host.Client, Id(1));
        clock.Advance(InviteEndpoints.Lifetime);

        using HttpResponseMessage unknown = await TakeAsync(host.Client, Id(9));
        using HttpResponseMessage taken = await TakeAsync(host.Client, Id(1));
        using HttpResponseMessage expired = await TakeAsync(host.Client, Id(2));
        using HttpResponseMessage malformed = await TakeAsync(host.Client, "not-an-id");

        foreach (HttpResponseMessage answer in new[] { unknown, taken, expired, malformed })
        {
            Assert.Equal(HttpStatusCode.NotFound, answer.StatusCode);
            Assert.Equal("not found", await answer.Content.ReadAsStringAsync());
            Assert.Equal("text/plain", answer.Content.Headers.ContentType?.MediaType);
        }
    }

    // AC-3: 60 minutes on the relay's clock.
    [Fact]
    public async Task Take_OneSecondBeforeExpiry_Is200()
    {
        FakeTimeProvider clock = Relays.Clock();
        using RelayHost host = new(folder, clock);
        using HttpResponseMessage posted = await PutAsync(host.Client, Id(1), Card);
        clock.Advance(TimeSpan.FromMinutes(60) - TimeSpan.FromSeconds(1));

        using HttpResponseMessage taken = await TakeAsync(host.Client, Id(1));

        Assert.Equal(HttpStatusCode.OK, taken.StatusCode);
    }

    // AC-3
    [Fact]
    public async Task Take_AtExpiry_Is404()
    {
        FakeTimeProvider clock = Relays.Clock();
        using RelayHost host = new(folder, clock);
        using HttpResponseMessage posted = await PutAsync(host.Client, Id(1), Card);
        clock.Advance(TimeSpan.FromMinutes(60));

        using HttpResponseMessage taken = await TakeAsync(host.Client, Id(1));

        Assert.Equal(HttpStatusCode.NotFound, taken.StatusCode);
    }

    // AC-3: the sweep deletes the row with no request.
    [Fact]
    public async Task Sweep_DeletesExpiredInvitesWithoutARequest()
    {
        FakeTimeProvider clock = Relays.Clock();
        using RelayHost host = new(folder, clock);
        using HttpResponseMessage posted = await PutAsync(host.Client, Id(1), Card);
        Assert.Equal(1, host.Store.InviteCount);

        clock.Advance(TimeSpan.FromMinutes(60));

        IMailboxStore store = host.Store;
        Wait.Until(() => store.InviteCount == 0, "the store's invite count is 0");
    }

    // AC-3: an invite left by an earlier run is swept at start.
    [Fact]
    public async Task Sweep_RunsAtStart()
    {
        FakeTimeProvider clock = Relays.Clock();
        using RelayHost host = new(folder, clock);
        using HttpResponseMessage posted = await PutAsync(host.Client, Id(1), Card);
        Relays.Execute(host.DatabaseFile, "UPDATE invites SET expires_at = 0;");

        host.Restart();

        IMailboxStore store = host.Store;
        Wait.Until(() => store.InviteCount == 0, "the store's invite count is 0");
    }

    // AC-3: an expired invite counts toward no cap and frees its id, swept or not.
    [Fact]
    public async Task Post_AfterExpiry_DoesNotCountTheExpiredInvite()
    {
        FakeTimeProvider clock = Relays.Clock();
        using RelayHost host = new(folder, clock, Caps(maxInvites: 1, clientMaxInvites: 1));
        using HttpResponseMessage first = await PutAsync(host.Client, Id(1), Card);
        clock.Advance(TimeSpan.FromMinutes(60));

        using HttpResponseMessage second = await PutAsync(host.Client, Id(1), Bytes(30));
        using HttpResponseMessage taken = await TakeAsync(host.Client, Id(1));

        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(Bytes(30), await taken.Content.ReadAsByteArrayAsync());
    }

    // AC-4: invite requests (takes included) and mailbox requests share the client's 120 per minute.
    [Fact]
    public async Task Requests_ShareTheRateLimitWithMailboxes()
    {
        using RelayHost host = new(folder, Relays.Clock());
        for (int index = 0; index < 60; index++)
        {
            using HttpResponseMessage take = await TakeAsync(host.Client, Id(index));
            Assert.Equal(HttpStatusCode.NotFound, take.StatusCode);
            using HttpResponseMessage mailbox = await Relays.PostAsync(host.Client, Relays.Ann.Mailbox, [1]);
            Assert.Equal(HttpStatusCode.Created, mailbox.StatusCode);
        }

        using HttpResponseMessage overTake = await TakeAsync(host.Client, Id(1));
        using HttpResponseMessage overPost = await PutAsync(host.Client, "short", Card, contentType: "text/plain");
        using HttpResponseMessage overMailbox = await Relays.PostAsync(host.Client, Relays.Ann.Mailbox, [1]);
        using HttpResponseMessage other = await TakeAsync(host.Client, Id(1), OtherIp);

        Assert.Equal(HttpStatusCode.TooManyRequests, overTake.StatusCode);
        Assert.Equal("too many requests", await overTake.Content.ReadAsStringAsync());
        // The rate limit is the first check: before the id and the content type.
        Assert.Equal(HttpStatusCode.TooManyRequests, overPost.StatusCode);
        Assert.Equal("too many requests", await overPost.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.TooManyRequests, overMailbox.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
    }

    // AC-4: nothing lists or reads invites.
    [Theory]
    [InlineData("GET", "/invites")]
    [InlineData("GET", "/invites/AAAAAAAAAAAAAAAAAAAAAQ")]
    [InlineData("GET", "/invites/AAAAAAAAAAAAAAAAAAAAAQ/take")]
    [InlineData("DELETE", "/invites/AAAAAAAAAAAAAAAAAAAAAQ")]
    [InlineData("PUT", "/invites/AAAAAAAAAAAAAAAAAAAAAQ")]
    [InlineData("POST", "/invites")]
    public async Task OtherInviteRoutes_AreNotOffered(string method, string path)
    {
        using RelayHost host = new(folder, Relays.Clock());
        using HttpResponseMessage posted = await PutAsync(host.Client, Id(1), Card);
        Assert.Equal("AAAAAAAAAAAAAAAAAAAAAQ", Id(1));

        using HttpRequestMessage request = new(new HttpMethod(method), path);
        using HttpResponseMessage answer = await host.Client.SendAsync(request);

        Assert.Contains(answer.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        Assert.Equal(1, host.Store.InviteCount);
    }

    // AC-4
    [Fact]
    public void Defaults_Are1000And20()
    {
        using RelayHost host = new(folder, Relays.Clock());

        RelayOptions options = host.Services.GetRequiredService<IOptions<RelayOptions>>().Value;

        Assert.Equal(1000, options.MaxInvites);
        Assert.Equal(20, options.ClientMaxInvites);
    }

    // The relay preamble of the ACs: the card and the id are never logged. Runs with the relay's own log levels.
    [Fact]
    public async Task Requests_LogNeitherTheIdNorTheCard()
    {
        using LogCapture logs = new();
        using RelayHost host = new(
            folder,
            Relays.Clock(),
            null,
            services => services.AddSingleton<ILoggerProvider>(logs));

        using HttpResponseMessage posted = await PutAsync(host.Client, Id(1), Card);
        using HttpResponseMessage refused = await PutAsync(host.Client, Id(1), Card);
        using HttpResponseMessage taken = await TakeAsync(host.Client, Id(1));
        using HttpResponseMessage missing = await TakeAsync(host.Client, Id(1));

        Assert.Equal(HttpStatusCode.Created, posted.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, taken.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        string card = System.Text.Encoding.ASCII.GetString(Card);
        Assert.DoesNotContain(logs.Lines, line => line.Message.Contains(Id(1), StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Lines, line => line.Message.Contains(card, StringComparison.Ordinal));
        Assert.DoesNotContain(
            logs.Lines, line => line.Message.Contains(Convert.ToBase64String(Card), StringComparison.Ordinal));
    }

    private static string Id(int number)
    {
        byte[] bytes = new byte[InviteEndpoints.IdBytes];
        bytes[^1] = (byte)number;
        bytes[^2] = (byte)(number >> 8);
        return Base64Url.EncodeToString(bytes);
    }

    private static byte[] Bytes(int count)
    {
        byte[] bytes = new byte[count];
        for (int index = 0; index < count; index++)
        {
            bytes[index] = (byte)(index % 251);
        }

        return bytes;
    }

    private static Dictionary<string, string?> Caps(int maxInvites, int clientMaxInvites)
    {
        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Relay:MaxInvites"] = maxInvites.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Relay:ClientMaxInvites"] = clientMaxInvites.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
    }

    private static async Task<HttpResponseMessage> PutAsync(
        HttpClient client,
        string id,
        byte[] card,
        string? clientIp = null,
        string? contentType = "application/octet-stream",
        bool chunked = false)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "/invites/" + id);
        request.Content = chunked ? new StreamContent(new UnknownLengthStream(card)) : new ByteArrayContent(card);
        if (contentType is not null)
        {
            request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        }

        if (chunked)
        {
            request.Headers.TransferEncodingChunked = true;
        }

        if (clientIp is not null)
        {
            request.Headers.Add(RelayHost.ClientIpHeader, clientIp);
        }

        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> TakeAsync(HttpClient client, string id, string? clientIp = null)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "/invites/" + id + "/take");
        if (clientIp is not null)
        {
            request.Headers.Add(RelayHost.ClientIpHeader, clientIp);
        }

        return await client.SendAsync(request);
    }

    /// <summary>A body whose length the client cannot declare.</summary>
    private sealed class UnknownLengthStream : MemoryStream
    {
        public UnknownLengthStream(byte[] bytes)
            : base(bytes)
        {
        }

        public override bool CanSeek => false;
    }
}
