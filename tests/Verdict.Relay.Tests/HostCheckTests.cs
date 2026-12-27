using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace Verdict.Relay.Tests;

/// <summary>Job 854: the relay answers only requests whose <c>Host</c> is one of its own names (the loopback names
/// and <c>Relay:HostNames</c>); any other gets <c>421</c> with no body, ahead of every endpoint and the rate
/// limit.</summary>
public sealed class HostCheckTests : IDisposable
{
    private const string Configured = "relay.example.com";
    private const string Foreign = "evil.test";

    private static readonly byte[] Blob = [1, 2, 3];
    private static readonly byte[] Card = "verdict-peer-v1.QW5u.c2lnbg.c2VhbA.Y2hlY2s"u8.ToArray();

    private readonly TempFolder folder = new();

    public void Dispose()
    {
        folder.Dispose();
    }

    // AC-1
    [Theory]
    [InlineData(Foreign)]
    [InlineData("evil.test:5480")]
    public async Task ForeignHostGets421OnAMailboxPostAndAnInvitePost(string host)
    {
        using RelayHost relay = new(folder, Relays.Clock(), Names(Configured));

        using HttpResponseMessage mailbox = await PostAsync(relay, "/mailboxes/" + Relays.Ann.Mailbox, host);
        using HttpResponseMessage invite = await PostAsync(relay, "/invites/" + InviteId(1), host, Card);

        await AssertRefusedAsync(mailbox);
        await AssertRefusedAsync(invite);
        Assert.Equal(0, Relays.CountMessages(relay.DatabaseFile));
        Assert.Equal(0, relay.Store.InviteCount);
    }

    // AC-2, AC-7: the loopback names and a configured one, with or without a port, in any case.
    [Theory]
    [InlineData("localhost")]
    [InlineData("localhost:5480")]
    [InlineData("LOCALHOST:9")]
    [InlineData("127.0.0.1")]
    [InlineData("127.0.0.1:5480")]
    [InlineData("[::1]")]
    [InlineData("[::1]:5480")]
    [InlineData("relay.example.com")]
    [InlineData("relay.example.com:443")]
    [InlineData("Relay.Example.COM:443")]
    [InlineData("RELAY.EXAMPLE.COM")]
    public async Task OwnNamesPass(string host)
    {
        using RelayHost relay = new(folder, Relays.Clock(), Names(Configured));

        using HttpResponseMessage mailbox = await PostAsync(relay, "/mailboxes/" + Relays.Ann.Mailbox, host);
        using HttpResponseMessage invite = await PostAsync(relay, "/invites/" + InviteId(1), host, Card);

        Assert.Equal(HttpStatusCode.Created, mailbox.StatusCode);
        Assert.Equal(HttpStatusCode.Created, invite.StatusCode);
        Assert.Equal(1, Relays.CountMessages(relay.DatabaseFile));
    }

    // AC-6: every path, the health endpoint and an unknown one included.
    [Fact]
    public async Task EveryPathGets421WithAForeignHostAndNothingIsStored()
    {
        using RelayHost relay = new(folder, Relays.Clock(), Names(Configured));
        string id = await Relays.PostedIdAsync(relay.Client, Relays.Ann.Mailbox, Blob);
        using HttpResponseMessage stored = await PostAsync(relay, "/invites/" + InviteId(1), "localhost", Card);
        Assert.Equal(HttpStatusCode.Created, stored.StatusCode);
        long nonces = Relays.CountNonces(relay.DatabaseFile);
        long claims = Relays.CountClaims(relay.DatabaseFile);
        string mailbox = "/mailboxes/" + Relays.Ann.Mailbox;
        DateTimeOffset now = relay.Clock.GetUtcNow();

        List<HttpRequestMessage> requests =
        [
            new(HttpMethod.Get, "/health"),
            Relays.Ann.Signed(HttpMethod.Get, mailbox, now, Nonces.Of(1)),
            Relays.Ann.Signed(HttpMethod.Delete, mailbox + "/messages/" + id, now, Nonces.Of(2)),
            new(HttpMethod.Post, "/invites/" + InviteId(1) + "/take"),
            Octets(HttpMethod.Post, "/mailboxes/" + Relays.Bob.Mailbox + "/context"),
            Octets(HttpMethod.Post, "/mailboxes/" + Relays.Bob.Mailbox),
            new(HttpMethod.Get, "/nothing"),
            new(HttpMethod.Post, "/nothing"),
        ];
        foreach (HttpRequestMessage request in requests)
        {
            request.Headers.Host = Foreign;
            using (request)
            {
                using HttpResponseMessage response = await relay.Client.SendAsync(request);
                await AssertRefusedAsync(response);
            }
        }

        Assert.Equal(1, Relays.CountMessages(relay.DatabaseFile));
        Assert.Equal(nonces, Relays.CountNonces(relay.DatabaseFile));
        Assert.Equal(claims, Relays.CountClaims(relay.DatabaseFile));
        Assert.Equal(1, relay.Store.InviteCount);
        Assert.Single(await Relays.ListAsync(relay, Relays.Ann, 3));
    }

    // AC-6: refused requests do not count toward RequestsPerMinute.
    [Fact]
    public async Task RefusedRequestsDoNotCountTowardTheRate()
    {
        using RelayHost relay = new(
            folder,
            Relays.Clock(),
            new Dictionary<string, string?> { ["Relay:RequestsPerMinute"] = "2" });
        string path = "/mailboxes/" + Relays.Ann.Mailbox;
        for (int index = 0; index < 3; index++)
        {
            using HttpResponseMessage refused = await PostAsync(relay, path, Foreign);
            await AssertRefusedAsync(refused);
        }

        using HttpResponseMessage first = await PostAsync(relay, path, "localhost");
        using HttpResponseMessage second = await PostAsync(relay, path, "localhost");
        using HttpResponseMessage third = await PostAsync(relay, path, "localhost");

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
    }

    // AC-7: exact names only, never contains, prefix or suffix.
    [Theory]
    [InlineData("relay.example.com.evil.test")]
    [InlineData("evil-relay.example.com")]
    [InlineData("relay.example.com.")]
    [InlineData("xrelay.example.com")]
    [InlineData("example.com")]
    [InlineData("127.0.0.2")]
    [InlineData("127.0.0.1.evil.test")]
    [InlineData("localhost.evil.test")]
    [InlineData("[::2]")]
    public async Task NameThatOnlyResemblesAnAllowedOneGets421(string host)
    {
        using RelayHost relay = new(folder, Relays.Clock(), Names(Configured));

        using HttpResponseMessage response = await PostAsync(relay, "/mailboxes/" + Relays.Ann.Mailbox, host);

        await AssertRefusedAsync(response);
        Assert.Equal(0, Relays.CountMessages(relay.DatabaseFile));
    }

    // AC-7: no Host or an empty one (TestServer always sends one, so the middleware is called directly).
    [Fact]
    public async Task NoOrEmptyHostGets421()
    {
        HostCheck check = new(Options.Create(new RelayOptions { HostNames = [Configured] }));

        Assert.False(check.Allows(default));
        Assert.False(check.Allows(new HostString("")));
        Assert.False(check.Allows(new HostString(":443")));
        Assert.True(check.Allows(new HostString("relay.example.com:443")));
        foreach (HostString host in new[] { default, new HostString("") })
        {
            (int status, bool called) = await InvokeAsync(check, host);
            Assert.Equal(StatusCodes.Status421MisdirectedRequest, status);
            Assert.False(called);
        }

        (int allowed, bool next) = await InvokeAsync(check, new HostString("localhost"));
        Assert.Equal(StatusCodes.Status200OK, allowed);
        Assert.True(next);
    }

    // AC-8: unset or the shipped empty list means loopback only.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutHostNamesOnlyLoopbackPasses(bool emptyValue)
    {
        Dictionary<string, string?>? settings = emptyValue
            ? new Dictionary<string, string?> { ["Relay:HostNames"] = "" }
            : null;
        using RelayHost relay = new(folder, Relays.Clock(), settings);
        string path = "/mailboxes/" + Relays.Ann.Mailbox;

        foreach (string host in new[] { "localhost", "127.0.0.1:5480", "[::1]" })
        {
            using HttpResponseMessage passed = await PostAsync(relay, path, host);
            Assert.Equal(HttpStatusCode.Created, passed.StatusCode);
        }

        using HttpResponseMessage refused = await PostAsync(relay, path, Configured);
        await AssertRefusedAsync(refused);
        Assert.Equal(3, Relays.CountMessages(relay.DatabaseFile));
    }

    // AC-8: several entries each pass.
    [Fact]
    public async Task SeveralEntriesEachPass()
    {
        using RelayHost relay = new(folder, Relays.Clock(), Names(Configured, "relay.example.ts.net", "[fd00::5]"));
        string path = "/mailboxes/" + Relays.Ann.Mailbox;

        foreach (string host in new[] { Configured, "relay.example.ts.net:443", "[FD00::5]:5480" })
        {
            using HttpResponseMessage passed = await PostAsync(relay, path, host);
            Assert.Equal(HttpStatusCode.Created, passed.StatusCode);
        }

        using HttpResponseMessage refused = await PostAsync(relay, path, "other.example.ts.net");
        await AssertRefusedAsync(refused);
    }

    // AC-9: no body, no Content-Type and no header holding the received or a configured name.
    [Fact]
    public async Task RefusalEchoesNoName()
    {
        using RelayHost relay = new(folder, Relays.Clock(), Names(Configured));

        using HttpResponseMessage response = await PostAsync(relay, "/mailboxes/" + Relays.Ann.Mailbox, Foreign);

        await AssertRefusedAsync(response);
        Assert.Null(response.Content.Headers.ContentType);
        IEnumerable<KeyValuePair<string, IEnumerable<string>>> headers = response.Headers.Concat(
            response.Content.Headers);
        foreach (KeyValuePair<string, IEnumerable<string>> header in headers)
        {
            foreach (string value in header.Value)
            {
                Assert.DoesNotContain(Foreign, value, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(Configured, value, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("example", value, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    // AC-3: --health-check against 127.0.0.1 on a real loopback listener, with HostNames unset and set.
    [Theory]
    [InlineData(null)]
    [InlineData(Configured)]
    public async Task HealthCheckPasses(string? hostName)
    {
        List<string> args =
        [
            "--urls=http://127.0.0.1:0",
            "--Relay:DataFolder=" + folder.Path,
            "--Relay:UpdatesEnabled=false",
        ];
        if (hostName is not null)
        {
            args.Add("--Relay:HostNames:0=" + hostName);
        }

        await using WebApplication app = Program.Build([.. args]);
        await app.StartAsync();
        string address = app.Urls.Single();

        int code = Program.Main([Program.HealthCheckArgument, address + "/health"]);

        Assert.Equal(0, code);
        await app.StopAsync();
    }

    private static Dictionary<string, string?> Names(params string[] names)
    {
        Dictionary<string, string?> settings = new(StringComparer.Ordinal);
        for (int index = 0; index < names.Length; index++)
        {
            settings["Relay:HostNames:" + index.ToString(System.Globalization.CultureInfo.InvariantCulture)] =
                names[index];
        }

        return settings;
    }

    private static string InviteId(int number)
    {
        byte[] bytes = new byte[InviteEndpoints.IdBytes];
        bytes[^1] = (byte)number;
        return Base64Url.EncodeToString(bytes);
    }

    private static HttpRequestMessage Octets(HttpMethod method, string path, byte[]? body = null)
    {
        HttpRequestMessage request = new(method, path);
        request.Content = new ByteArrayContent(body ?? Blob);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return request;
    }

    private static async Task<HttpResponseMessage> PostAsync(
        RelayHost relay,
        string path,
        string host,
        byte[]? body = null)
    {
        using HttpRequestMessage request = Octets(HttpMethod.Post, path, body);
        request.Headers.Host = host;
        return await relay.Client.SendAsync(request);
    }

    private static async Task AssertRefusedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.MisdirectedRequest, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
    }

    private static async Task<(int Status, bool Called)> InvokeAsync(HostCheck check, HostString host)
    {
        DefaultHttpContext context = new() { RequestServices = new Provider(check) };
        context.Request.Host = host;
        bool called = false;
        await HostCheck.CheckAsync(context, _ =>
        {
            called = true;
            return Task.CompletedTask;
        });
        return (context.Response.StatusCode, called);
    }

    /// <summary>Hands out the one <see cref="HostCheck"/> the middleware asks for.</summary>
    private sealed class Provider : IServiceProvider
    {
        private readonly HostCheck check;

        public Provider(HostCheck check)
        {
            this.check = check;
        }

        public object? GetService(Type serviceType)
        {
            return serviceType == typeof(HostCheck) ? check : null;
        }
    }
}
