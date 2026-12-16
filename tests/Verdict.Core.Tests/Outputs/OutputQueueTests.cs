using Verdict.Core.Outputs;

namespace Verdict.Core.Tests.Outputs;

/// <summary>AC-8: one item per channel, retry back-off, failures, never-retried failed items, one run at a
/// time.</summary>
public sealed class OutputQueueTests
{
    [Fact]
    public async Task EnqueueAddsOneItemPerChannelAndRunPublishesThem()
    {
        FakeTimeProvider clock = new(Requests.Start);
        ScriptedChannel adr = new("adr", () => PublishResult.Published);
        ScriptedChannel hook = new("hook", () => PublishResult.Published);
        InMemoryOutputStore store = new();
        OutputQueue queue = new([adr, hook], store, clock);

        IReadOnlyList<OutputItem> items = queue.Enqueue(Records.Decided());
        IReadOnlyList<OutputItem> again = queue.Enqueue(Records.Decided());
        await queue.RunDueAsync(CancellationToken.None);

        Assert.Equal(["adr", "hook"], items.Select(item => item.ChannelName));
        Assert.Equal(items, again);
        Assert.Equal(2, store.All().Count);
        Assert.All(items, item => Assert.Equal(OutputState.Published, item.State));
        Assert.Equal(1, adr.Calls);
        Assert.Equal(1, hook.Calls);
        Assert.Empty(queue.Failures);
    }

    [Fact]
    public async Task RetryLaterWaitsItsDelayShowsInFailuresAndLeavesThemWhenPublished()
    {
        FakeTimeProvider clock = new(Requests.Start);
        ScriptedChannel channel = new(
            "adr",
            () => PublishResult.RetryLater("Repo offline."),
            () => PublishResult.RetryLater("Repo offline."),
            () => PublishResult.Published);
        OutputQueue queue = new([channel], new InMemoryOutputStore(), clock);
        OutputItem item = Assert.Single(queue.Enqueue(Records.Decided()));

        await queue.RunDueAsync(CancellationToken.None);
        OutputItem failure = Assert.Single(queue.Failures);
        Assert.Same(item, failure);
        Assert.Equal(1, failure.Attempts);
        Assert.Equal("Repo offline.", failure.LastError);
        Assert.Equal(Requests.Start.AddSeconds(30), item.NextAttemptAt);

        clock.Advance(TimeSpan.FromSeconds(29));
        await queue.RunDueAsync(CancellationToken.None);
        Assert.Equal(1, channel.Calls);

        clock.Advance(TimeSpan.FromSeconds(1));
        await queue.RunDueAsync(CancellationToken.None);
        Assert.Equal(2, channel.Calls);
        Assert.Equal(2, Assert.Single(queue.Failures).Attempts);
        Assert.Equal(clock.GetUtcNow().AddSeconds(60), item.NextAttemptAt);

        clock.Advance(TimeSpan.FromSeconds(60));
        await queue.RunDueAsync(CancellationToken.None);
        Assert.Equal(3, channel.Calls);
        Assert.Equal(OutputState.Published, item.State);
        Assert.Empty(queue.Failures);
    }

    [Fact]
    public async Task RetryDelaysDoubleFrom30SecondsAndStopAtOneHour()
    {
        FakeTimeProvider clock = new(Requests.Start);
        ScriptedChannel channel = new("adr", () => PublishResult.RetryLater("Down."));
        OutputQueue queue = new([channel], new InMemoryOutputStore(), clock);
        OutputItem item = Assert.Single(queue.Enqueue(Records.Decided()));
        List<double> waits = [];

        for (int attempt = 1; attempt <= 9; attempt++)
        {
            await queue.RunDueAsync(CancellationToken.None);
            Assert.Equal(attempt, channel.Calls);
            TimeSpan wait = item.NextAttemptAt - clock.GetUtcNow();
            waits.Add(wait.TotalSeconds);
            clock.Advance(wait);
        }

        Assert.Equal([30, 60, 120, 240, 480, 960, 1920, 3600, 3600], waits);
    }

    [Fact]
    public async Task FailedItemIsNeverRetriedAndStaysInFailures()
    {
        FakeTimeProvider clock = new(Requests.Start);
        ScriptedChannel channel = new("adr", () => PublishResult.Failed("Never."));
        OutputQueue queue = new([channel], new InMemoryOutputStore(), clock);
        OutputItem item = Assert.Single(queue.Enqueue(Records.Decided()));

        await queue.RunDueAsync(CancellationToken.None);
        clock.Advance(TimeSpan.FromDays(2));
        await queue.RunDueAsync(CancellationToken.None);

        Assert.Equal(1, channel.Calls);
        Assert.Equal(OutputState.Failed, item.State);
        OutputItem failure = Assert.Single(queue.Failures);
        Assert.Equal("Never.", failure.LastError);
    }

    [Fact]
    public async Task ChannelThatThrowsCountsAsRetryLater()
    {
        FakeTimeProvider clock = new(Requests.Start);
        ScriptedChannel channel = new("adr", () => throw new InvalidOperationException("peer text here"));
        OutputQueue queue = new([channel], new InMemoryOutputStore(), clock);
        OutputItem item = Assert.Single(queue.Enqueue(Records.Decided()));

        await queue.RunDueAsync(CancellationToken.None);

        Assert.Equal(OutputState.Pending, item.State);
        Assert.Equal(1, item.Attempts);
        Assert.Equal("The channel threw an error.", item.LastError);
        Assert.Equal(Requests.Start.AddSeconds(30), item.NextAttemptAt);
    }

    [Fact]
    public async Task TwoConcurrentRunsRunEachItemOnce()
    {
        FakeTimeProvider clock = new(Requests.Start);
        ScriptedChannel channel = new("adr", () => PublishResult.Published);
        channel.Block();
        OutputQueue queue = new([channel], new InMemoryOutputStore(), clock);
        OutputItem item = Assert.Single(queue.Enqueue(Records.Decided()));

        Task first = Task.Run(() => queue.RunDueAsync(CancellationToken.None));
        Relay.Waits.Until(() => channel.Calls == 1, "the channel entered once");
        Task second = Task.Run(() => queue.RunDueAsync(CancellationToken.None));
        channel.Release();
        await Task.WhenAll(first, second).WaitAsync(Relay.Waits.BackgroundWorkLimit);

        Assert.Equal(1, channel.Calls);
        Assert.Equal(OutputState.Published, item.State);
    }

    [Fact]
    public void ChannelNamesMustBeUnique()
    {
        FakeTimeProvider clock = new(Requests.Start);
        ScriptedChannel one = new("adr", () => PublishResult.Published);
        ScriptedChannel two = new("adr", () => PublishResult.Published);

        Assert.Throws<ArgumentException>(() => new OutputQueue([one, two], new InMemoryOutputStore(), clock));
    }
}
