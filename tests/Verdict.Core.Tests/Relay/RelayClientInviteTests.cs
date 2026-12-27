using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Verdict.Core.Identity;
using Verdict.Core.Relay;
using Verdict.Core.Tests.Identity;
using Verdict.Tests.Shared;

namespace Verdict.Core.Tests.Relay;

/// <summary>AC-6: the client's invite calls, per relay answer and transport fault, and against the real
/// relay.</summary>
public sealed class RelayClientInviteTests
{
    private const string Id = "AAAAAAAAAAAAAAAAAAAAAQ";

    private static readonly byte[] Card = Encoding.UTF8.GetBytes("verdict-peer-v1.QW5u.c2lnbg.c2VhbA.Y2hlY2s");

    [Theory]
    [InlineData(201, RelayInviteOutcome.Stored)]
    [InlineData(429, RelayInviteOutcome.Full)]
    [InlineData(507, RelayInviteOutcome.Full)]
    [InlineData(404, RelayInviteOutcome.NotOffered)]
    [InlineData(405, RelayInviteOutcome.NotOffered)]
    [InlineData(400, RelayInviteOutcome.Failed)]
    [InlineData(409, RelayInviteOutcome.Failed)]
    [InlineData(413, RelayInviteOutcome.Failed)]
    [InlineData(415, RelayInviteOutcome.Failed)]
    [InlineData(500, RelayInviteOutcome.Failed)]
    [InlineData(200, RelayInviteOutcome.Failed)]
    public async Task Put_MapsTheStatus(int status, RelayInviteOutcome expected)
    {
        using FakeHttpHandler handler = new(_ => FakeHttpHandler.Status((HttpStatusCode)status));
        using HttpClient http = new(handler);

        RelayInviteOutcome outcome = await Client(http).PutInviteAsync(Id, Card, CancellationToken.None);

        Assert.Equal(expected, outcome);
    }

    [Fact]
    public async Task Put_PostsTheCardUnsigned()
    {
        using FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.Created));
        using HttpClient http = new(handler);

        await Client(http).PutInviteAsync(Id, Card, CancellationToken.None);

        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://relay.example/base/invites/" + Id, request.Uri.AbsoluteUri);
        Assert.Equal("application/octet-stream", request.ContentType);
        Assert.Equal(Card, request.Body);
        Assert.DoesNotContain(request.Headers.Keys, name => name.StartsWith("X-Verdict-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Put_ANetworkErrorIsFailed()
    {
        using FakeHttpHandler handler = new(_ => throw new HttpRequestException("down"));
        using HttpClient http = new(handler);

        RelayInviteOutcome outcome = await Client(http).PutInviteAsync(Id, Card, CancellationToken.None);

        Assert.Equal(RelayInviteOutcome.Failed, outcome);
    }

    [Fact]
    public async Task Put_ATimeoutIsFailed()
    {
        using FakeHttpHandler handler = new(_ => throw new TaskCanceledException("timed out"));
        using HttpClient http = new(handler);

        RelayInviteOutcome outcome = await Client(http).PutInviteAsync(Id, Card, CancellationToken.None);

        Assert.Equal(RelayInviteOutcome.Failed, outcome);
    }

    [Fact]
    public async Task Put_LetsACancellationThrough()
    {
        // The handler ends the request as a real one does when the caller's token is cancelled.
        using CancellationTokenSource cancel = new();
        using FakeHttpHandler handler = new(_ => throw new TaskCanceledException("cancelled", null, cancel.Token));
        using HttpClient http = new(handler);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Client(http).PutInviteAsync(Id, Card, cancel.Token));
    }

    [Fact]
    public async Task Take_ReturnsTheBytesOfA200()
    {
        using FakeHttpHandler handler = new(_ => Bytes(Card));
        using HttpClient http = new(handler);

        RelayInviteTake take = await Client(http).TakeInviteAsync(Id, CancellationToken.None);

        Assert.Equal(RelayTakeOutcome.Taken, take.Outcome);
        Assert.Equal(Card, take.Card);
        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://relay.example/base/invites/" + Id + "/take", request.Uri.AbsoluteUri);
        Assert.Empty(request.Body);
        Assert.DoesNotContain(request.Headers.Keys, name => name.StartsWith("X-Verdict-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Take_Takes512Bytes()
    {
        byte[] largest = new byte[512];
        using FakeHttpHandler handler = new(_ => Bytes(largest));
        using HttpClient http = new(handler);

        RelayInviteTake take = await Client(http).TakeInviteAsync(Id, CancellationToken.None);

        Assert.Equal(RelayTakeOutcome.Taken, take.Outcome);
        Assert.Equal(largest, take.Card);
    }

    [Fact]
    public async Task Take_A404IsNotFound()
    {
        using FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.NotFound, "not found"));
        using HttpClient http = new(handler);

        RelayInviteTake take = await Client(http).TakeInviteAsync(Id, CancellationToken.None);

        Assert.Equal(RelayTakeOutcome.NotFound, take.Outcome);
        Assert.Null(take.Card);
    }

    // A declared length over 512 and a body of unknown length over 512.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Take_ABodyOver512BytesThrows(bool unknownLength)
    {
        using FakeHttpHandler handler = new(_ => Bytes(new byte[513], unknownLength));
        using HttpClient http = new(handler);

        RelayException error = await Assert.ThrowsAsync<RelayException>(
            () => Client(http).TakeInviteAsync(Id, CancellationToken.None));

        Assert.Equal("The relay answer is too large.", error.Message);
    }

    [Theory]
    [InlineData(201)]
    [InlineData(204)]
    [InlineData(400)]
    [InlineData(403)]
    [InlineData(405)]
    [InlineData(409)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    [InlineData(507)]
    public async Task Take_AnotherStatusIsRefused(int status)
    {
        using FakeHttpHandler handler = new(_ => FakeHttpHandler.Status((HttpStatusCode)status));
        using HttpClient http = new(handler);

        RelayInviteTake take = await Client(http).TakeInviteAsync(Id, CancellationToken.None);

        Assert.Equal(RelayTakeOutcome.Refused, take.Outcome);
        Assert.Null(take.Card);
    }

    [Fact]
    public async Task Take_ANetworkErrorThrows()
    {
        using FakeHttpHandler handler = new(_ => throw new HttpRequestException("down"));
        using HttpClient http = new(handler);

        RelayException error = await Assert.ThrowsAsync<RelayException>(
            () => Client(http).TakeInviteAsync(Id, CancellationToken.None));

        Assert.Equal("The relay could not be reached.", error.Message);
    }

    [Fact]
    public async Task Take_ATimeoutThrows()
    {
        using FakeHttpHandler handler = new(_ => throw new TaskCanceledException("timed out"));
        using HttpClient http = new(handler);

        RelayException error = await Assert.ThrowsAsync<RelayException>(
            () => Client(http).TakeInviteAsync(Id, CancellationToken.None));

        Assert.Equal("The relay did not answer in time.", error.Message);
    }

    [Fact]
    public async Task Take_LetsACancellationThrough()
    {
        // The handler ends the request as a real one does when the caller's token is cancelled.
        using CancellationTokenSource cancel = new();
        using FakeHttpHandler handler = new(_ => throw new TaskCanceledException("cancelled", null, cancel.Token));
        using HttpClient http = new(handler);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Client(http).TakeInviteAsync(Id, cancel.Token));
    }

    [Fact]
    public async Task InviteRoundTripAgainstTheRealRelay()
    {
        string folder = Path.Combine(Path.GetTempPath(), "verdict-core-relay-tests", Guid.NewGuid().ToString("N"));
        try
        {
            FakeTimeProvider clock = new(Requests.Start);
            using (WebApplicationFactory<global::Verdict.Relay.Program> relay = Relay(folder, clock))
            {
                using HttpClient http = relay.CreateClient();
                RelayClient client = new(http, http.BaseAddress!, new TestRelaySigner(1), clock, new FakeNonceSource());
                InviteCode code = InviteCode.Create(new FixedRandomSource(3), Card);

                RelayInviteOutcome stored = await client.PutInviteAsync(code.Id, Card, CancellationToken.None);
                RelayInviteOutcome again = await client.PutInviteAsync(code.Id, Card, CancellationToken.None);
                RelayInviteTake taken = await client.TakeInviteAsync(code.Id, CancellationToken.None);
                RelayInviteTake gone = await client.TakeInviteAsync(code.Id, CancellationToken.None);

                Assert.Equal(RelayInviteOutcome.Stored, stored);
                Assert.Equal(RelayInviteOutcome.Failed, again); // 409
                Assert.Equal(RelayTakeOutcome.Taken, taken.Outcome);
                Assert.True(InviteCode.Parse(code.Text).Matches(taken.Card!));
                Assert.Equal(RelayTakeOutcome.NotFound, gone.Outcome);
            }
        }
        finally
        {
            // The relay factory and its HttpClient are disposed above, so the host has let go of relay.db.
            TempFolders.Delete(folder);
        }

        Assert.False(Directory.Exists(folder));
    }

    private static RelayClient Client(HttpClient http)
    {
        FakeTimeProvider clock = new(Requests.Start);
        return new RelayClient(
            http, new Uri("https://relay.example/base/"), new TestRelaySigner(1), clock, new FakeNonceSource());
    }

    private static HttpResponseMessage Bytes(byte[] body, bool unknownLength = false)
    {
        HttpContent content = unknownLength
            ? new StreamContent(new UnknownLengthStream(body))
            : new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static WebApplicationFactory<global::Verdict.Relay.Program> Relay(string folder, FakeTimeProvider clock)
    {
        return new WebApplicationFactory<global::Verdict.Relay.Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Relay:DataFolder", folder);
            builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(clock));
        });
    }

    /// <summary>A body whose length is not known before it is read.</summary>
    private sealed class UnknownLengthStream : MemoryStream
    {
        public UnknownLengthStream(byte[] bytes)
            : base(bytes)
        {
        }

        public override bool CanSeek => false;
    }
}
