using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.Data.Sqlite;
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
    public void Defaults_Are1000_20And100()
    {
        using RelayHost host = new(folder, Relays.Clock());

        RelayOptions options = host.Services.GetRequiredService<IOptions<RelayOptions>>().Value;

        Assert.Equal(1000, options.MaxInvites);
        Assert.Equal(20, options.ClientMaxInvites);
        Assert.Equal(100, options.NetworkMaxInvites);
    }

    // Job 747, AC-1: an IPv6 network is a /48, whatever /64 the client posts from.
    [Fact]
    public async Task Post_WhenTheIpv6NetworkHoldsNetworkMaxInvites_Is429ForThat48Only()
    {
        using RelayHost host = new(folder, Relays.Clock(), Caps(1000, 20, networkMaxInvites: 2));
        using HttpResponseMessage first = await PutAsync(host.Client, Id(1), Card, "2001:db8:1:1::1");
        using HttpResponseMessage second = await PutAsync(host.Client, Id(2), Card, "2001:db8:1:2::1");

        using HttpResponseMessage third = await PutAsync(host.Client, Id(3), Card, "2001:db8:1:3::1");
        int countAfterRefusal = host.Store.InviteCount;
        using HttpResponseMessage other = await PutAsync(host.Client, Id(3), Card, "2001:db8:2:1::1");

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Equal("network full", await third.Content.ReadAsStringAsync());
        Assert.Equal(2, countAfterRefusal);
        Assert.Equal(HttpStatusCode.Created, other.StatusCode);
        Assert.Equal(3, host.Store.InviteCount);
    }

    // Job 747, AC-2: an IPv4 network is a /24, also for an IPv4-mapped IPv6 address.
    [Fact]
    public async Task Post_WhenTheIpv4NetworkHoldsNetworkMaxInvites_Is429ForThat24Only()
    {
        using RelayHost host = new(folder, Relays.Clock(), Caps(1000, 20, networkMaxInvites: 2));
        using HttpResponseMessage first = await PutAsync(host.Client, Id(1), Card, "198.51.100.1");
        using HttpResponseMessage second = await PutAsync(host.Client, Id(2), Card, "198.51.100.2");

        using HttpResponseMessage third = await PutAsync(host.Client, Id(3), Card, "198.51.100.3");
        using HttpResponseMessage mapped = await PutAsync(host.Client, Id(3), Card, "::ffff:198.51.100.4");
        int countAfterRefusals = host.Store.InviteCount;
        using HttpResponseMessage other = await PutAsync(host.Client, Id(3), Card, "198.51.101.1");

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Equal("network full", await third.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.TooManyRequests, mapped.StatusCode);
        Assert.Equal("network full", await mapped.Content.ReadAsStringAsync());
        Assert.Equal(2, countAfterRefusals);
        Assert.Equal(HttpStatusCode.Created, other.StatusCode);
        Assert.Equal(3, host.Store.InviteCount);
    }

    // Job 820, AC-1 and AC-5; job 976, AC-8: a 6to4 address with a global embedded IPv4 shares the network bucket
    // of that IPv4 /24; one with a non-global embedded IPv4 keeps its /48.
    [Fact]
    public async Task Post_WhenA6to4AddressAndItsEmbeddedIpv4Share24_Is429ForThat24()
    {
        using RelayHost host = new(folder, Relays.Clock(), Caps(1000, 20, networkMaxInvites: 2));
        using HttpResponseMessage first = await PutAsync(host.Client, Id(1), Card, "8.1.2.1");
        using HttpResponseMessage second = await PutAsync(host.Client, Id(2), Card, "2002:0801:0202::1");

        using HttpResponseMessage third = await PutAsync(host.Client, Id(3), Card, "2002:0801:0203:5::1");
        int countAfterRefusal = host.Store.InviteCount;
        using HttpResponseMessage other = await PutAsync(host.Client, Id(3), Card, "2002:0801:0301::1");

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Equal("network full", await third.Content.ReadAsStringAsync());
        Assert.Equal(2, countAfterRefusal);
        Assert.Equal(HttpStatusCode.Created, other.StatusCode);
        Assert.Equal(3, host.Store.InviteCount);
    }

    // Job 976, AC-8: a 6to4 address that embeds 198.51.100/24 (special-purpose) is not counted in that /24.
    [Fact]
    public async Task Post_WhenA6to4AddressEmbedsANonGlobalIpv4_IsNotCountedInThat24()
    {
        using RelayHost host = new(folder, Relays.Clock(), Caps(1000, 20, networkMaxInvites: 1));
        using HttpResponseMessage first = await PutAsync(host.Client, Id(1), Card, "198.51.100.1");
        using HttpResponseMessage sixToFour = await PutAsync(host.Client, Id(2), Card, "2002:c633:6402::1");
        using HttpResponseMessage native = await PutAsync(host.Client, Id(3), Card, "198.51.100.2");

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, sixToFour.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, native.StatusCode);
        Assert.Equal("network full", await native.Content.ReadAsStringAsync());
        Assert.Equal(2, host.Store.InviteCount);
    }

    // Job 747, AC-3: client full wins over network full, network full over an id that exists.
    [Fact]
    public async Task Post_ChecksTheClientThenTheNetworkThenTheId()
    {
        using RelayHost host = new(folder, Relays.Clock(), Caps(1000, 1, networkMaxInvites: 1));
        using HttpResponseMessage stored = await PutAsync(host.Client, Id(1), Card, "198.51.100.1");

        // The client and its network are both at their cap, and id 1 exists.
        using HttpResponseMessage clientFull = await PutAsync(host.Client, Id(2), Card, "198.51.100.1");
        using HttpResponseMessage networkFull = await PutAsync(host.Client, Id(1), Card, "198.51.100.2");
        using HttpResponseMessage conflict = await PutAsync(host.Client, Id(1), Card, "198.51.101.1");

        Assert.Equal(HttpStatusCode.Created, stored.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, clientFull.StatusCode);
        Assert.Equal("client full", await clientFull.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.TooManyRequests, networkFull.StatusCode);
        Assert.Equal("network full", await networkFull.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("conflict", await conflict.Content.ReadAsStringAsync());
        Assert.Equal(1, host.Store.InviteCount);
    }

    // Job 747, AC-3: relay full wins over client full and network full.
    [Fact]
    public async Task Post_RelayFullWinsOverNetworkFull()
    {
        using RelayHost host = new(folder, Relays.Clock(), Caps(1, 1, networkMaxInvites: 1));
        using HttpResponseMessage stored = await PutAsync(host.Client, Id(1), Card, "198.51.100.1");

        using HttpResponseMessage sameClient = await PutAsync(host.Client, Id(2), Card, "198.51.100.1");
        using HttpResponseMessage sameNetwork = await PutAsync(host.Client, Id(2), Card, "198.51.100.2");

        Assert.Equal(HttpStatusCode.Created, stored.StatusCode);
        Assert.Equal(HttpStatusCode.InsufficientStorage, sameClient.StatusCode);
        Assert.Equal("relay full", await sameClient.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.InsufficientStorage, sameNetwork.StatusCode);
        Assert.Equal("relay full", await sameNetwork.Content.ReadAsStringAsync());
    }

    // Job 747, AC-4: a taken invite counts for no network.
    [Fact]
    public async Task Post_AfterATake_FitsTheNetworkAgain()
    {
        using RelayHost host = new(folder, Relays.Clock(), Caps(1000, 20, networkMaxInvites: 1));
        using HttpResponseMessage first = await PutAsync(host.Client, Id(1), Card, "2001:db8:1:1::1");
        using HttpResponseMessage refused = await PutAsync(host.Client, Id(2), Card, "2001:db8:1:2::1");
        using HttpResponseMessage taken = await TakeAsync(host.Client, Id(1));

        using HttpResponseMessage second = await PutAsync(host.Client, Id(2), Card, "2001:db8:1:2::1");

        Assert.Equal("network full", await refused.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, taken.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
    }

    // Job 747, AC-4: an expired invite counts for no network: the count query ignores it, swept or not.
    [Fact]
    public async Task Post_AfterExpiry_FitsTheNetworkAgain()
    {
        FakeTimeProvider clock = Relays.Clock();
        using RelayHost host = new(folder, clock, Caps(1000, 20, networkMaxInvites: 1));
        using HttpResponseMessage first = await PutAsync(host.Client, Id(1), Card, "2001:db8:1:1::1");
        using HttpResponseMessage refused = await PutAsync(host.Client, Id(2), Card, "2001:db8:1:2::1");
        clock.Advance(TimeSpan.FromMinutes(60));

        using HttpResponseMessage second = await PutAsync(host.Client, Id(2), Card, "2001:db8:1:2::1");

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal("network full", await refused.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
    }

    // Job 747, AC-5: the row holds the hashed network, never the address or its prefix.
    [Fact]
    public async Task Post_StoresTheHashedNetwork_SharedByOne48()
    {
        using RelayHost host = new(folder, Relays.Clock());
        using HttpResponseMessage first = await PutAsync(host.Client, Id(1), Card, "2001:db8:1:1::1");
        using HttpResponseMessage second = await PutAsync(host.Client, Id(2), Card, "2001:db8:1:2::1");
        using HttpResponseMessage third = await PutAsync(host.Client, Id(3), Card, "2001:db8:2:1::1");
        using HttpResponseMessage fourth = await PutAsync(host.Client, Id(4), Card, "198.51.100.1");

        string? network = Relays.InviteNetwork(host.DatabaseFile, Id(1));
        string? ipv4Network = Relays.InviteNetwork(host.DatabaseFile, Id(4));

        Assert.NotNull(network);
        Assert.Equal(43, network.Length);
        Assert.True(MailboxKey.IsBase64Url(network));
        Assert.NotEqual(Relays.InviteSender(host.DatabaseFile, Id(1)), network);
        Assert.DoesNotContain("2001", network, StringComparison.Ordinal);
        Assert.DoesNotContain("db8", network, StringComparison.Ordinal);
        Assert.Equal(network, Relays.InviteNetwork(host.DatabaseFile, Id(2)));
        Assert.NotEqual(network, Relays.InviteNetwork(host.DatabaseFile, Id(3)));
        Assert.NotNull(ipv4Network);
        Assert.Equal(43, ipv4Network.Length);
        Assert.NotEqual(Relays.InviteSender(host.DatabaseFile, Id(4)), ipv4Network);
        Assert.DoesNotContain("198.51.100", ipv4Network, StringComparison.Ordinal);
    }

    // Job 747, AC-5 and AC-8: the network prefix is new text; the client prefix is as it was.
    [Theory]
    [InlineData("2001:db8:1:2:3:4:5:6", "2001:db8:1:2::/64", "2001:db8:1::/48")]
    [InlineData("198.51.100.7", "198.51.100.7", "198.51.100.0/24")]
    [InlineData("::ffff:198.51.100.7", "198.51.100.7", "198.51.100.0/24")]
    [InlineData("unknown", "unknown", "unknown")]
    // Job 820, AC-4 and AC-6: outside 2002::/16 the /48 stays. Job 976, AC-6: 198.51.100/24 is special-purpose, so
    // a 6to4 address embedding it keeps its /48; mapped special-purpose IPv4 still counts by its /24.
    [InlineData("2002:c633:6407:1:2:3:4:5", "2002:c633:6407:1::/64", "2002:c633:6407::/48")]
    [InlineData("2002:c633:64ff::1", "2002:c633:64ff::/64", "2002:c633:64ff::/48")]
    [InlineData("2002:c633:6401:1:2:3:4:5", "2002:c633:6401:1::/64", "2002:c633:6401::/48")]
    [InlineData("2003:c633:6401::1", "2003:c633:6401::/64", "2003:c633:6401::/48")]
    [InlineData("2003:0801:0203::1", "2003:801:203::/64", "2003:801:203::/48")]
    [InlineData("10.0.0.1", "10.0.0.1", "10.0.0.0/24")]
    [InlineData("::ffff:10.0.0.1", "10.0.0.1", "10.0.0.0/24")]
    [InlineData("8.1.2.3", "8.1.2.3", "8.1.2.0/24")]
    // Job 976, AC-1: a global embedded IPv4 still counts by its /24.
    [InlineData("2002:0801:0203::", "2002:801:203::/64", "8.1.2.0/24")]
    [InlineData("2002:0801:02ff:1:2:3:4:5", "2002:801:2ff:1::/64", "8.1.2.0/24")]
    public void Prefixes_AreThe64AndThe48_OrTheAddressAndThe24(string client, string prefix, string network)
    {
        Assert.Equal(prefix, ClientShare.PrefixOf(client));
        Assert.Equal(network, ClientShare.NetworkPrefixOf(client));
    }

    // Job 976, AC-2 and AC-5: a 6to4 address whose embedded IPv4 is in an IANA special-purpose range keeps its /48;
    // just outside a range (172.15.255.255, 172.32.0.0 and the other neighbours) the embedded /24 counts.
    [Theory]
    [InlineData("2002:0001:0203::1", "2002:1:203::/48")]
    [InlineData("2002:0a00:0001::", "2002:a00:1::/48")]
    [InlineData("2002:0aff:ffff::", "2002:aff:ffff::/48")]
    [InlineData("2002:6440:0001::", "2002:6440:1::/48")]
    [InlineData("2002:647f:ffff::", "2002:647f:ffff::/48")]
    [InlineData("2002:7f00:0001::", "2002:7f00:1::/48")]
    [InlineData("2002:a9fe:0101::", "2002:a9fe:101::/48")]
    [InlineData("2002:ac10:0000::", "2002:ac10::/48")]
    [InlineData("2002:ac1f:ffff::", "2002:ac1f:ffff::/48")]
    [InlineData("2002:c000:0001::", "2002:c000:1::/48")]
    [InlineData("2002:c000:0201::", "2002:c000:201::/48")]
    [InlineData("2002:c058:6301::", "2002:c058:6301::/48")]
    [InlineData("2002:c0a8:0101::", "2002:c0a8:101::/48")]
    [InlineData("2002:c612:0001::", "2002:c612:1::/48")]
    [InlineData("2002:c613:ffff::", "2002:c613:ffff::/48")]
    [InlineData("2002:c633:6401::", "2002:c633:6401::/48")]
    [InlineData("2002:cb00:7101::", "2002:cb00:7101::/48")]
    [InlineData("2002:e000:0001::", "2002:e000:1::/48")]
    [InlineData("2002:efff:ffff::", "2002:efff:ffff::/48")]
    [InlineData("2002:f000:0001::", "2002:f000:1::/48")]
    [InlineData("2002:ffff:ffff::", "2002:ffff:ffff::/48")]
    [InlineData("2002:ac0f:ffff::", "172.15.255.0/24")]
    [InlineData("2002:ac20:0000::", "172.32.0.0/24")]
    [InlineData("2002:0100:0001::", "1.0.0.0/24")]
    [InlineData("2002:0b00:0001::", "11.0.0.0/24")]
    [InlineData("2002:643f:ffff::", "100.63.255.0/24")]
    [InlineData("2002:6480:0001::", "100.128.0.0/24")]
    [InlineData("2002:a9fd:0101::", "169.253.1.0/24")]
    [InlineData("2002:c001:0001::", "192.1.0.0/24")]
    [InlineData("2002:c611:ffff::", "198.17.255.0/24")]
    [InlineData("2002:c614:0001::", "198.20.0.0/24")]
    [InlineData("2002:c633:6501::", "198.51.101.0/24")]
    [InlineData("2002:dfff:ffff::", "223.255.255.0/24")]
    public void NetworkPrefixOf_A6to4WithANonGlobalIpv4_IsThe48_JustOutsideTheEmbedded24(string client, string network)
    {
        Assert.Equal(network, ClientShare.NetworkPrefixOf(client));
    }

    // Job 747, AC-7: a relay.db of job 743 (invites without the network column) gets the column at start.
    [Fact]
    public async Task Start_OnARelayDbWithoutTheNetworkColumn_AddsIt_AndKeepsItsInvite()
    {
        string file = Path.Combine(folder.Path, SqliteMailboxStore.FileName);
        WriteJob743Invites(file, Id(1), Bytes(40), Relays.Start + TimeSpan.FromMinutes(30));
        using RelayHost host = new(folder, Relays.Clock(), Caps(2, 20, networkMaxInvites: 1));

        // The old invite counts for no network (the cap is 1), and for MaxInvites (2).
        using HttpResponseMessage posted = await PutAsync(host.Client, Id(2), Card, "198.51.100.1");
        using HttpResponseMessage relayFull = await PutAsync(host.Client, Id(3), Card, "192.0.2.1");
        using HttpResponseMessage taken = await TakeAsync(host.Client, Id(1));

        Assert.Equal(HttpStatusCode.Created, posted.StatusCode);
        Assert.Equal(HttpStatusCode.InsufficientStorage, relayFull.StatusCode);
        Assert.Equal(HttpStatusCode.OK, taken.StatusCode);
        Assert.Equal(Bytes(40), await taken.Content.ReadAsByteArrayAsync());
        string? network = Relays.InviteNetwork(host.DatabaseFile, Id(2));
        Assert.NotNull(network);
        Assert.Equal(43, network.Length);
        Assert.Equal(1, Relays.CountIndexes(host.DatabaseFile, "invites_network"));
    }

    // Job 747, AC-7: the old invite's row keeps no network value.
    [Fact]
    public void Start_OnARelayDbWithoutTheNetworkColumn_LeavesTheOldRowWithoutANetwork()
    {
        string file = Path.Combine(folder.Path, SqliteMailboxStore.FileName);
        WriteJob743Invites(file, Id(1), Bytes(40), Relays.Start + TimeSpan.FromMinutes(30));

        using RelayHost host = new(folder, Relays.Clock());

        Assert.Equal(1, host.Store.InviteCount);
        Assert.Null(Relays.InviteNetwork(host.DatabaseFile, Id(1)));
    }

    // Job 747, AC-8: the rate limit still counts by /64: two /64s of one /48 each have their own budget.
    [Fact]
    public async Task RateLimit_IsStillPer64_NotPerNetwork()
    {
        using RelayHost host = new(folder, Relays.Clock());
        for (int index = 0; index < 120; index++)
        {
            using HttpResponseMessage take = await TakeAsync(host.Client, Id(index), "2001:db8:1:1::1");
            Assert.Equal(HttpStatusCode.NotFound, take.StatusCode);
        }

        using HttpResponseMessage over = await TakeAsync(host.Client, Id(1), "2001:db8:1:1::1");
        using HttpResponseMessage other = await TakeAsync(host.Client, Id(1), "2001:db8:1:2::1");

        Assert.Equal(HttpStatusCode.TooManyRequests, over.StatusCode);
        Assert.Equal("too many requests", await over.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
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

    /// <summary>A relay.db with the invites table of job 743 (no network column) and one invite in it.</summary>
    private static void WriteJob743Invites(string file, string id, byte[] card, DateTimeOffset expiresAt)
    {
        SqliteConnectionStringBuilder builder = new()
        {
            DataSource = file,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        };
        using SqliteConnection connection = new(builder.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            """
            CREATE TABLE invites (
                id TEXT PRIMARY KEY,
                card BLOB NOT NULL,
                expires_at INTEGER NOT NULL,
                sender TEXT NOT NULL);
            CREATE INDEX invites_sender ON invites (sender);
            CREATE INDEX invites_expiry ON invites (expires_at);
            INSERT INTO invites (id, card, expires_at, sender) VALUES ($id, $card, $expires, $sender);
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.Add("$card", SqliteType.Blob).Value = card;
        command.Parameters.AddWithValue("$expires", expiresAt.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$sender", new string('s', 43));
        command.ExecuteNonQuery();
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

    private static Dictionary<string, string?> Caps(int maxInvites, int clientMaxInvites, int networkMaxInvites = 100)
    {
        System.Globalization.CultureInfo invariant = System.Globalization.CultureInfo.InvariantCulture;
        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Relay:MaxInvites"] = maxInvites.ToString(invariant),
            ["Relay:ClientMaxInvites"] = clientMaxInvites.ToString(invariant),
            ["Relay:NetworkMaxInvites"] = networkMaxInvites.ToString(invariant),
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
