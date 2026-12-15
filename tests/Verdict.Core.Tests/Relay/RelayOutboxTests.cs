using System.Net;
using Verdict.Core.Relay;

namespace Verdict.Core.Tests.Relay;

/// <summary>AC-10: not-yet-delivered items, retry back-off (30 s doubling, capped at 1 h), delivered and
/// failed.</summary>
public sealed class RelayOutboxTests
{
    private static readonly TestRelaySigner Ann = new(1);
    private static readonly TestRelaySigner Bob = new(2);

    public static TheoryData<string> RetryableFailures()
    {
        return ["network error", "500", "503", "429"];
    }

    [Theory]
    [MemberData(nameof(RetryableFailures))]
    public async Task FailedAttemptStaysNotYetDeliveredAndRetriesAfter30Seconds(string failure)
    {
        FakeTimeProvider clock = new(Requests.Start);
        FakeHttpHandler handler = new(_ => Failure(failure));
        (RelayOutbox outbox, InMemoryOutboxStore store, HttpClient http) = Create(handler, clock);
        using (http)
        {
            OutboxItem item = outbox.Enqueue("item-1", Bob.PublicKey, [1]);

            await outbox.SendDueAsync(CancellationToken.None);
            Assert.Equal(OutboxState.NotYetDelivered, item.State);
            Assert.Equal(Requests.Start.AddSeconds(30), item.NextAttemptAt);

            clock.Advance(TimeSpan.FromSeconds(29));
            await outbox.SendDueAsync(CancellationToken.None);
            Assert.Equal(1, handler.Count);

            handler.Answer(_ => FakeHttpHandler.Status(HttpStatusCode.Created, """{"id":"m1"}"""));
            clock.Advance(TimeSpan.FromSeconds(1));
            await outbox.SendDueAsync(CancellationToken.None);

            Assert.Equal(2, handler.Count);
            Assert.Equal(OutboxState.Delivered, item.State);
            Assert.Equal("m1", item.MessageId);
            Assert.Empty(store.Due(clock.GetUtcNow().AddDays(1)));
        }
    }

    [Fact]
    public async Task RetryWaitsDoubleFrom30SecondsAndStopAtOneHour()
    {
        FakeTimeProvider clock = new(Requests.Start);
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.ServiceUnavailable));
        (RelayOutbox outbox, InMemoryOutboxStore _, HttpClient http) = Create(handler, clock);
        using (http)
        {
            OutboxItem item = outbox.Enqueue("item-1", Bob.PublicKey, [1]);
            List<double> waits = [];
            for (int attempt = 1; attempt <= 10; attempt++)
            {
                await outbox.SendDueAsync(CancellationToken.None);
                Assert.Equal(attempt, handler.Count);
                TimeSpan wait = item.NextAttemptAt - clock.GetUtcNow();
                waits.Add(wait.TotalSeconds);
                clock.Advance(wait);
            }

            Assert.Equal([30, 60, 120, 240, 480, 960, 1920, 3600, 3600, 3600], waits);
            Assert.Equal(OutboxState.NotYetDelivered, item.State);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge)]
    public async Task RejectedBlobFailsAndIsNeverRetried(HttpStatusCode status)
    {
        FakeTimeProvider clock = new(Requests.Start);
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(status));
        (RelayOutbox outbox, InMemoryOutboxStore store, HttpClient http) = Create(handler, clock);
        using (http)
        {
            OutboxItem item = outbox.Enqueue("item-1", Bob.PublicKey, [1]);

            await outbox.SendDueAsync(CancellationToken.None);
            clock.Advance(TimeSpan.FromDays(1));
            await outbox.SendDueAsync(CancellationToken.None);

            Assert.Equal(OutboxState.Failed, item.State);
            Assert.Equal((int)status, item.LastStatusCode);
            Assert.Equal(1, handler.Count);
            Assert.Empty(store.Due(clock.GetUtcNow()));
        }
    }

    [Fact]
    public async Task OversizedBlobFailsWithoutARequest()
    {
        FakeTimeProvider clock = new(Requests.Start);
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.Created));
        (RelayOutbox outbox, InMemoryOutboxStore _, HttpClient http) = Create(handler, clock);
        using (http)
        {
            OutboxItem item = outbox.Enqueue("item-1", Bob.PublicKey, new byte[65537]);

            await outbox.SendDueAsync(CancellationToken.None);

            Assert.Equal(OutboxState.Failed, item.State);
            Assert.Equal(0, handler.Count);
        }
    }

    [Fact]
    public async Task DeliveredOn201()
    {
        FakeTimeProvider clock = new(Requests.Start);
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.Created, """{"id":"m9"}"""));
        (RelayOutbox outbox, InMemoryOutboxStore store, HttpClient http) = Create(handler, clock);
        using (http)
        {
            OutboxItem item = outbox.Enqueue("item-1", Bob.PublicKey, [1]);

            await outbox.SendDueAsync(CancellationToken.None);

            Assert.Equal(OutboxState.Delivered, item.State);
            Assert.Equal("m9", item.MessageId);
            Assert.Same(item, store.Find("item-1"));
        }
    }

    private static HttpResponseMessage Failure(string failure)
    {
        return failure switch
        {
            "network error" => throw new HttpRequestException("connection refused"),
            "500" => FakeHttpHandler.Status(HttpStatusCode.InternalServerError),
            "503" => FakeHttpHandler.Status(HttpStatusCode.ServiceUnavailable),
            _ => FakeHttpHandler.Status(HttpStatusCode.TooManyRequests),
        };
    }

    private static (RelayOutbox Outbox, InMemoryOutboxStore Store, HttpClient Http) Create(
        FakeHttpHandler handler,
        FakeTimeProvider clock)
    {
        HttpClient http = new(handler);
        RelayClient client = new(http, new Uri("http://relay.lan/"), Ann, clock, new FakeNonceSource());
        InMemoryOutboxStore store = new();
        return (new RelayOutbox(client, store, clock), store, http);
    }
}
