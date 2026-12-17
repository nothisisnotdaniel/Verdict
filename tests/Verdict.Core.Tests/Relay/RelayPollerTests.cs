using System.Net;
using Verdict.Core.Relay;
using Verdict.Tests.Shared;

namespace Verdict.Core.Tests.Relay;

/// <summary>AC-11: the poll interval, delete only after the inbox accepted, polling on after a failure,
/// cancel.</summary>
public sealed class RelayPollerTests
{
    private const string TwoMessages =
        """
        [{"id":"m1","receivedAt":"2026-12-15T08:59:00Z","blob":"AQ=="},
         {"id":"m2","receivedAt":"2026-12-15T08:59:30Z","blob":"Ag=="}]
        """;

    private static readonly TestRelaySigner Ann = new(1);
    private static readonly TestRelaySigner Bob = new(2);

    [Fact]
    public async Task PollsAtStartAndThenEvery60Seconds()
    {
        FakeTimeProvider clock = new(Requests.Start);
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.OK, "[]"));
        using HttpClient http = new(handler);
        RelayPoller poller = Poller(http, clock, new FakeRelayInbox(_ => true), out _);
        using CancellationTokenSource stop = new();

        Task run = poller.RunAsync(stop.Token);
        Waits.Until(() => poller.CompletedPolls == 1, "the first poll");
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(1, handler.Count);
        clock.Advance(TimeSpan.FromSeconds(1));
        handler.WaitForCount(2);
        Waits.Until(() => poller.CompletedPolls == 2, "the second poll");
        clock.Advance(TimeSpan.FromSeconds(60));
        handler.WaitForCount(3);

        Assert.Equal(RelayPoller.DefaultInterval, poller.Interval);
        Assert.All(handler.Requests, request => Assert.Equal(HttpMethod.Get, request.Method));
        stop.Cancel();
        await run;
    }

    [Fact]
    public async Task DeletesOnlyMessagesTheInboxAccepted()
    {
        FakeTimeProvider clock = new(Requests.Start);
        FakeHttpHandler handler = new(Relay(TwoMessages));
        using HttpClient http = new(handler);
        FakeRelayInbox inbox = new(message => message.Id == "m2");
        RelayPoller poller = Poller(http, clock, inbox, out _);

        await poller.PollOnceAsync(CancellationToken.None);

        Assert.Equal(["m1", "m2"], inbox.Received.Select(message => message.Id));
        Assert.Equal([(byte)1], inbox.Received[0].Blob);
        RecordedRequest delete = Assert.Single(handler.Requests, request => request.Method == HttpMethod.Delete);
        Assert.EndsWith("/messages/m2", delete.Uri.AbsolutePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ThrowingInboxLeavesTheMessageOnTheRelay()
    {
        FakeTimeProvider clock = new(Requests.Start);
        FakeHttpHandler handler = new(Relay(TwoMessages));
        using HttpClient http = new(handler);
        FakeRelayInbox inbox = new(message => message.Id == "m1"
            ? throw new InvalidOperationException("disk full")
            : true);
        RelayPoller poller = Poller(http, clock, inbox, out _);

        await poller.PollOnceAsync(CancellationToken.None);

        RecordedRequest delete = Assert.Single(handler.Requests, request => request.Method == HttpMethod.Delete);
        Assert.EndsWith("/messages/m2", delete.Uri.AbsolutePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task KeepsPollingAfterAFailedPollAndSendsTheOutbox()
    {
        FakeTimeProvider clock = new(Requests.Start);
        FakeHttpHandler handler = new(_ => throw new HttpRequestException("relay down"));
        using HttpClient http = new(handler);
        RelayPoller poller = Poller(http, clock, new FakeRelayInbox(_ => true), out RelayOutbox outbox);
        OutboxItem item = outbox.Enqueue("item-1", Bob.PublicKey, [5]);
        using CancellationTokenSource stop = new();

        Task run = poller.RunAsync(stop.Token);
        Waits.Until(() => poller.CompletedPolls == 1, "the failed first poll");
        Assert.Equal(1, poller.FailedPolls);
        Assert.Equal(OutboxState.NotYetDelivered, item.State);
        handler.Answer(request => request.Method == HttpMethod.Post
            ? FakeHttpHandler.Status(HttpStatusCode.Created, """{"id":"m5"}""")
            : FakeHttpHandler.Status(HttpStatusCode.OK, "[]"));
        clock.Advance(TimeSpan.FromSeconds(60));
        Waits.Until(() => poller.CompletedPolls == 2, "the second poll");

        Assert.Equal(1, poller.FailedPolls);
        Assert.Equal(OutboxState.Delivered, item.State);
        stop.Cancel();
        await run;
    }

    [Fact]
    public async Task StopsOnCancellation()
    {
        FakeTimeProvider clock = new(Requests.Start);
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.OK, "[]"));
        using HttpClient http = new(handler);
        RelayPoller poller = Poller(http, clock, new FakeRelayInbox(_ => true), out _);
        using CancellationTokenSource stop = new();

        Task run = poller.RunAsync(stop.Token);
        Waits.Until(() => poller.CompletedPolls == 1, "the first poll");
        stop.Cancel();
        await run;
        clock.Advance(TimeSpan.FromMinutes(10));

        Assert.True(run.IsCompletedSuccessfully);
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task UsesTheConfiguredInterval()
    {
        FakeTimeProvider clock = new(Requests.Start);
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.OK, "[]"));
        using HttpClient http = new(handler);
        RelayClient client = new(http, new Uri("http://relay.lan/"), Ann, clock, new FakeNonceSource());
        RelayOutbox outbox = new(client, new InMemoryOutboxStore(), clock);
        RelayPoller poller = new(client, new FakeRelayInbox(_ => true), outbox, clock, TimeSpan.FromSeconds(10));
        using CancellationTokenSource stop = new();

        Task run = poller.RunAsync(stop.Token);
        Waits.Until(() => poller.CompletedPolls == 1, "the first poll");
        clock.Advance(TimeSpan.FromSeconds(10));
        handler.WaitForCount(2);

        stop.Cancel();
        await run;
    }

    private static Func<RecordedRequest, HttpResponseMessage> Relay(string list)
    {
        return request => request.Method == HttpMethod.Get
            ? FakeHttpHandler.Status(HttpStatusCode.OK, list)
            : FakeHttpHandler.Status(HttpStatusCode.NoContent);
    }

    private static RelayPoller Poller(
        HttpClient http,
        FakeTimeProvider clock,
        FakeRelayInbox inbox,
        out RelayOutbox outbox)
    {
        RelayClient client = new(http, new Uri("http://relay.lan/"), Ann, clock, new FakeNonceSource());
        outbox = new RelayOutbox(client, new InMemoryOutboxStore(), clock);
        return new RelayPoller(client, inbox, outbox, clock);
    }
}
