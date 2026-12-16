using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Verdict.Core.Relay;
using Verdict.Tests.Shared;

namespace Verdict.Core.Tests.Relay;

/// <summary>Job 721, AC-8: <see cref="RelayPoller.PollFinished"/> is raised once per finished poll, says whether the
/// poll reached the relay, and is not raised for a cancelled poll.</summary>
public sealed class RelayPollerEventTests
{
    private static readonly TestRelaySigner Ann = new(1);
    private static readonly TestRelaySigner Bob = new(2);

    [Fact]
    public async Task FetchSucceedsAgainstTheRealRelay_RaisedOnceWithTrue()
    {
        string folder = Path.Combine(Path.GetTempPath(), "verdict-core-relay-tests", Guid.NewGuid().ToString("N"));
        try
        {
            FakeTimeProvider clock = new(Requests.Start);
            using (WebApplicationFactory<global::Verdict.Relay.Program> relay = Relay(folder, clock))
            {
                using HttpClient http = relay.CreateClient();
                RelayClient client = new(http, http.BaseAddress!, Ann, clock, new FakeNonceSource());
                RelayOutbox outbox = new(client, new InMemoryOutboxStore(), clock);
                RelayPoller poller = new(client, new FakeRelayInbox(_ => true), outbox, clock);
                List<bool> calls = Record(poller);

                await poller.PollOnceAsync(CancellationToken.None);

                Assert.Equal([true], calls);
            }
        }
        finally
        {
            TempFolders.Delete(folder);
        }
    }

    [Fact]
    public async Task FetchFailsNothingDelivered_RaisedOnceWithFalse()
    {
        FakeTimeProvider clock = new(Requests.Start);
        FakeHttpHandler handler = new(_ => throw new HttpRequestException("relay down"));
        using HttpClient http = new(handler);
        RelayPoller poller = Poller(http, clock, out RelayOutbox outbox);
        OutboxItem item = outbox.Enqueue("item-1", Bob.PublicKey, [5]);
        List<bool> calls = Record(poller);

        await poller.PollOnceAsync(CancellationToken.None);

        Assert.Equal([false], calls);
        Assert.Equal(OutboxState.NotYetDelivered, item.State);
        Assert.Equal(1, item.Attempts);
    }

    [Fact]
    public async Task FetchRefusedWith500_RaisedWithFalse()
    {
        FakeTimeProvider clock = new(Requests.Start);
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.InternalServerError, "<b>x</b>"));
        using HttpClient http = new(handler);
        RelayPoller poller = Poller(http, clock, out _);
        List<bool> calls = Record(poller);

        await poller.PollOnceAsync(CancellationToken.None);

        Assert.Equal([false], calls);
    }

    [Fact]
    public async Task FetchFailsButAPostIsDelivered_RaisedWithTrue()
    {
        FakeTimeProvider clock = new(Requests.Start);
        FakeHttpHandler handler = new(request => request.Method == HttpMethod.Post
            ? FakeHttpHandler.Status(HttpStatusCode.Created, """{"id":"m5"}""")
            : throw new HttpRequestException("fetch fails"));
        using HttpClient http = new(handler);
        RelayPoller poller = Poller(http, clock, out RelayOutbox outbox);
        OutboxItem item = outbox.Enqueue("item-1", Bob.PublicKey, [5]);
        List<bool> calls = Record(poller);

        await poller.PollOnceAsync(CancellationToken.None);

        Assert.Equal([true], calls);
        Assert.Equal(OutboxState.Delivered, item.State);
    }

    [Fact]
    public async Task EachPollRaisesItOnce()
    {
        FakeTimeProvider clock = new(Requests.Start);
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.OK, "[]"));
        using HttpClient http = new(handler);
        RelayPoller poller = Poller(http, clock, out _);
        List<bool> calls = Record(poller);

        await poller.PollOnceAsync(CancellationToken.None);
        handler.Answer(_ => throw new HttpRequestException("relay down"));
        await poller.PollOnceAsync(CancellationToken.None);

        Assert.Equal([true, false], calls);
        Assert.Equal(2, poller.CompletedPolls);
    }

    [Fact]
    public async Task CancelledPoll_NotRaised()
    {
        FakeTimeProvider clock = new(Requests.Start);
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.OK, "[]"));
        using HttpClient http = new(handler);
        RelayPoller poller = Poller(http, clock, out _);
        List<bool> calls = Record(poller);
        using CancellationTokenSource cancel = new();
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => poller.PollOnceAsync(cancel.Token));

        Assert.Empty(calls);
    }

    [Fact]
    public async Task ThrowingSubscriber_DoesNotFailThePoll()
    {
        FakeTimeProvider clock = new(Requests.Start);
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.OK, "[]"));
        using HttpClient http = new(handler);
        RelayPoller poller = Poller(http, clock, out _);
        poller.PollFinished += _ => throw new InvalidOperationException("subscriber fails");

        await poller.PollOnceAsync(CancellationToken.None);

        Assert.Equal(1, poller.CompletedPolls);
        Assert.Equal(0, poller.FailedPolls);
    }

    private static List<bool> Record(RelayPoller poller)
    {
        List<bool> calls = [];
        poller.PollFinished += reached =>
        {
            lock (calls)
            {
                calls.Add(reached);
            }
        };
        return calls;
    }

    private static RelayPoller Poller(HttpClient http, FakeTimeProvider clock, out RelayOutbox outbox)
    {
        RelayClient client = new(http, new Uri("http://relay.lan/"), Ann, clock, new FakeNonceSource());
        outbox = new RelayOutbox(client, new InMemoryOutboxStore(), clock);
        return new RelayPoller(client, new FakeRelayInbox(_ => true), outbox, clock);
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
