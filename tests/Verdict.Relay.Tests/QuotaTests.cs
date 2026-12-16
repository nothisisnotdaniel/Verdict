using System.Globalization;
using System.Net;

namespace Verdict.Relay.Tests;

/// <summary>AC-4: mailbox quotas, the total storage cap, the per-IP limit and <c>X-Forwarded-For</c>.</summary>
public sealed class QuotaTests
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    [Fact]
    public async Task MailboxWith1000MessagesRefusesTheNextPostWith429()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        Fill(host, 999, 1);

        using HttpResponseMessage thousandth = await Relays.PostAsync(host.Client, Relays.Ann.Mailbox, [1]);
        using HttpResponseMessage refused = await Relays.PostAsync(host.Client, Relays.Ann.Mailbox, [1]);

        Assert.Equal(HttpStatusCode.Created, thousandth.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal(1000, Relays.CountMessages(host.DatabaseFile));
    }

    [Fact]
    public async Task MailboxHolding10MegabytesRefusesTheNextPostWith429()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        Fill(host, 159, 65536);
        Fill(host, 1, 65535);

        using HttpResponseMessage last = await Relays.PostAsync(host.Client, Relays.Ann.Mailbox, [1]);
        using HttpResponseMessage refused = await Relays.PostAsync(host.Client, Relays.Ann.Mailbox, [1]);

        Assert.Equal(HttpStatusCode.Created, last.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal(161, Relays.CountMessages(host.DatabaseFile));
    }

    [Fact]
    public async Task FullMailboxDoesNotLimitAnotherMailbox()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        Fill(host, 1000, 1);

        using HttpResponseMessage response = await Relays.PostAsync(host.Client, Relays.Bob.Mailbox, [1]);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task RelayHoldingMaxTotalBytesRefusesAPostToAnyMailboxWith507()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock(), TotalCap(100));
        Fill(host, 1, 99);

        using HttpResponseMessage last = await Relays.PostAsync(host.Client, Relays.Bob.Mailbox, [1]);
        using HttpResponseMessage refused = await Relays.PostAsync(host.Client, Relays.Bob.Mailbox, [1]);

        Assert.Equal(HttpStatusCode.Created, last.StatusCode);
        Assert.Equal(HttpStatusCode.InsufficientStorage, refused.StatusCode);
        Assert.Equal(2, Relays.CountMessages(host.DatabaseFile));
        Assert.Equal(100, host.Store.TotalBytes);
    }

    [Fact]
    public async Task PostWhoseDeclaredSizeWouldPassMaxTotalBytesIsRefusedWith507()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock(), TotalCap(100));
        Fill(host, 1, 90);

        using HttpResponseMessage refused = await Relays.PostAsync(host.Client, Relays.Bob.Mailbox, new byte[11]);
        using HttpResponseMessage fits = await Relays.PostAsync(host.Client, Relays.Bob.Mailbox, new byte[10]);

        Assert.Equal(HttpStatusCode.InsufficientStorage, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Created, fits.StatusCode);
        Assert.Equal(2, Relays.CountMessages(host.DatabaseFile));
    }

    [Fact]
    public async Task TotalBytesSurviveARestartAndADeleteFreesRoom()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock(), TotalCap(100));
        Fill(host, 2, 50);
        host.Restart();

        using HttpResponseMessage refused = await Relays.PostAsync(host.Client, Relays.Bob.Mailbox, [1]);
        string id = host.Store.List(Relays.Ann.Mailbox, DateTimeOffset.MinValue, 1)[0].Id;
        Assert.True(host.Store.Delete(Relays.Ann.Mailbox, id));
        using HttpResponseMessage accepted = await Relays.PostAsync(host.Client, Relays.Bob.Mailbox, [1]);

        Assert.Equal(HttpStatusCode.InsufficientStorage, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        Assert.Equal(51, host.Store.TotalBytes);
    }

    [Fact]
    public async Task PurgeOfExpiredMessagesFreesTotalBytes()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock(), TotalCap(100));
        Wait.Until(() => host.Store.PurgeCount == 1, "the purge at start");
        StoredMessage? old = host.Store.TryAdd(
            Relays.Ann.Mailbox,
            new byte[100],
            null,
            Relays.Start.AddDays(-31),
            DateTimeOffset.MinValue,
            int.MaxValue,
            long.MaxValue,
            long.MaxValue,
            long.MaxValue,
            long.MaxValue,
            out _);
        Assert.NotNull(old);
        using HttpResponseMessage refused = await Relays.PostAsync(host.Client, Relays.Bob.Mailbox, [1]);

        host.Store.Purge(Relays.Start.AddDays(-30), Relays.Start.AddDays(-7), Relays.Start);
        using HttpResponseMessage accepted = await Relays.PostAsync(host.Client, Relays.Bob.Mailbox, [1]);

        Assert.Equal(HttpStatusCode.InsufficientStorage, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        Assert.Equal(1, host.Store.TotalBytes);
    }

    [Fact]
    public async Task ClientOver120RequestsInAMinuteGets429UntilTheWindowPasses()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());

        await AllCreatedAsync(host, 120, "198.51.100.1", _ => null);
        using HttpResponseMessage over = await PostOneAsync(host, "198.51.100.1");
        using HttpResponseMessage otherClient = await PostOneAsync(host, "198.51.100.2");
        host.Clock.Advance(TimeSpan.FromSeconds(59));
        using HttpResponseMessage stillOver = await PostOneAsync(host, "198.51.100.1");
        host.Clock.Advance(TimeSpan.FromSeconds(1));
        using HttpResponseMessage nextWindow = await PostOneAsync(host, "198.51.100.1");

        Assert.Equal(HttpStatusCode.TooManyRequests, over.StatusCode);
        Assert.Equal(HttpStatusCode.Created, otherClient.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, stillOver.StatusCode);
        Assert.Equal(HttpStatusCode.Created, nextWindow.StatusCode);
        Assert.Equal(122, Relays.CountMessages(host.DatabaseFile));
    }

    [Fact]
    public async Task IPv6AddressesInOneSlash64ShareOneBudgetAndOtherSlash64sKeepTheirOwn()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());

        await AllCreatedAsync(host, 120, i => "2001:db8:1:2::" + (i / 3 + 1).ToString("x", Invariant), _ => null);
        using HttpResponseMessage over = await PostOneAsync(host, "2001:db8:1:2:ff::9");
        using HttpResponseMessage otherPrefix = await PostOneAsync(host, "2001:db8:1:3::1");
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        using HttpResponseMessage nextWindow = await PostOneAsync(host, "2001:db8:1:2:ff::9");

        Assert.Equal(HttpStatusCode.TooManyRequests, over.StatusCode);
        Assert.Equal("too many requests", await over.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, otherPrefix.StatusCode);
        Assert.Equal(HttpStatusCode.Created, nextWindow.StatusCode);
        Assert.Equal(122, Relays.CountMessages(host.DatabaseFile));
    }

    [Fact]
    public async Task IPv4MappedAddressSharesTheBudgetOfItsIPv4Address()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());

        await AllCreatedAsync(host, 120, "198.51.100.1", _ => null);
        using HttpResponseMessage mapped = await PostOneAsync(host, "::ffff:198.51.100.1");
        using HttpResponseMessage otherClient = await PostOneAsync(host, "198.51.100.2");

        Assert.Equal(HttpStatusCode.TooManyRequests, mapped.StatusCode);
        Assert.Equal("too many requests", await mapped.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, otherClient.StatusCode);
    }

    [Fact]
    public async Task TrustedForwardedForCountsForwardedIPv6ClientsByTheirSlash64()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock(), Trusted());

        await AllCreatedAsync(host, 120, "::1", i => "10.0.0.1, 2001:db8:5:6::" + (i + 1).ToString("x", Invariant));
        using HttpResponseMessage over = await PostOneAsync(host, "127.0.0.1", "2001:db8:5:6:abcd::1");
        using HttpResponseMessage otherPrefix = await PostOneAsync(host, "::1", "2001:db8:5:7::1");

        Assert.Equal(HttpStatusCode.TooManyRequests, over.StatusCode);
        Assert.Equal("too many requests", await over.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, otherPrefix.StatusCode);
    }

    [Fact]
    public async Task ForwardedForIsIgnoredWhenNotTrusted()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());

        await AllCreatedAsync(host, 120, "127.0.0.1", i => "192.0.2." + i);
        using HttpResponseMessage over = await PostOneAsync(host, "127.0.0.1", "192.0.2.200");

        Assert.Equal(HttpStatusCode.TooManyRequests, over.StatusCode);
    }

    [Fact]
    public async Task TrustedForwardedForCountsTheForwardedClientForLoopbackConnections()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock(), Trusted());

        await AllCreatedAsync(host, 121, "127.0.0.1", i => "10.0.0.1, 192.0.2." + i);
        await AllCreatedAsync(host, 120, "::1", _ => "192.0.2.250");
        using HttpResponseMessage over = await PostOneAsync(host, "::1", "192.0.2.250");

        Assert.Equal(HttpStatusCode.TooManyRequests, over.StatusCode);
    }

    [Fact]
    public async Task TrustedForwardedForIsIgnoredForOtherConnections()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock(), Trusted());

        await AllCreatedAsync(host, 120, "198.51.100.7", i => "192.0.2." + i);
        using HttpResponseMessage over = await Relays.PostAsync(
            host.Client,
            Relays.Ann.Mailbox,
            [1],
            "198.51.100.7",
            "192.0.2.201");

        Assert.Equal(HttpStatusCode.TooManyRequests, over.StatusCode);
    }

    private static Dictionary<string, string?> TotalCap(long bytes)
    {
        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Relay:MaxTotalBytes"] = bytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
    }

    private static Dictionary<string, string?> Trusted()
    {
        return new Dictionary<string, string?>(StringComparer.Ordinal) { ["Relay:TrustForwardedFor"] = "true" };
    }

    private static Task<HttpResponseMessage> PostOneAsync(RelayHost host, string clientIp, string? forwardedFor = null)
    {
        return Relays.PostAsync(host.Client, Relays.Ann.Mailbox, [1], clientIp, forwardedFor);
    }

    private static Task AllCreatedAsync(
        RelayHost host,
        int count,
        string clientIp,
        Func<int, string?> forwardedFor)
    {
        return AllCreatedAsync(host, count, _ => clientIp, forwardedFor);
    }

    private static async Task AllCreatedAsync(
        RelayHost host,
        int count,
        Func<int, string> clientIp,
        Func<int, string?> forwardedFor)
    {
        for (int i = 0; i < count; i++)
        {
            using HttpResponseMessage response = await Relays.PostAsync(
                host.Client,
                Relays.Ann.Mailbox,
                [1],
                clientIp(i),
                forwardedFor(i));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }
    }

    private static void Fill(RelayHost host, int count, int size)
    {
        for (int i = 0; i < count; i++)
        {
            StoredMessage? stored = host.Store.TryAdd(
                Relays.Ann.Mailbox,
                new byte[size],
                null,
                Relays.Start,
                DateTimeOffset.MinValue,
                int.MaxValue,
                long.MaxValue,
                long.MaxValue,
                long.MaxValue,
                long.MaxValue,
                out _);
            Assert.NotNull(stored);
        }
    }
}
