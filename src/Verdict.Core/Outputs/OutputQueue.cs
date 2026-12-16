using Verdict.Core.Relay;

namespace Verdict.Core.Outputs;

/// <summary>
/// Publishes each decision record on every channel and keeps the ones not published yet, so no decision is lost.
/// A <see cref="PublishOutcome.RetryLater"/> waits as the relay outbox does (<see cref="RelayOutbox.RetryDelay"/>:
/// 30 s doubling, capped at 1 h); a <see cref="PublishOutcome.Failed"/> item is never retried. An exception thrown by
/// a channel counts as RetryLater with <see cref="ChannelThrew"/>.
/// </summary>
public sealed class OutputQueue
{
    public const string ChannelThrew = "The channel threw an error.";
    public const string ChannelMissing = "No channel with this name is configured.";

    private readonly Dictionary<string, IOutputChannel> channels = new(StringComparer.Ordinal);
    private readonly List<IOutputChannel> order = [];
    private readonly IOutputStore store;
    private readonly TimeProvider time;
    private readonly SemaphoreSlim running = new(1, 1);

    public OutputQueue(IEnumerable<IOutputChannel> channels, IOutputStore store, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(time);
        foreach (IOutputChannel channel in channels)
        {
            ArgumentNullException.ThrowIfNull(channel, nameof(channels));
            if (!this.channels.TryAdd(channel.Name, channel))
            {
                throw new ArgumentException("Channel names must be unique.", nameof(channels));
            }

            order.Add(channel);
        }

        this.store = store;
        this.time = time;
    }

    /// <summary>Items whose last attempt failed: pending a retry, or failed for good.</summary>
    public IReadOnlyList<OutputItem> Failures => store.All().Where(item => item.LastAttemptFailed).ToList();

    /// <summary>
    /// Adds one item per channel for the record; they run with the next <see cref="RunDueAsync"/>. A channel that
    /// already has an item for this request and round (<see cref="DecisionRecord.PublicationId"/>) keeps it (no second
    /// item); a later round of the same request gets new items.
    /// </summary>
    public IReadOnlyList<OutputItem> Enqueue(DecisionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        List<OutputItem> items = [];
        foreach (IOutputChannel channel in order)
        {
            OutputItem? existing = store.Find(channel.Name, record.PublicationId);
            if (existing is not null)
            {
                items.Add(existing);
                continue;
            }

            OutputItem item = new(channel.Name, record, time.GetUtcNow());
            store.Add(item);
            items.Add(item);
        }

        return items;
    }

    /// <summary>Tries every item whose attempt is due; one run at a time.</summary>
    public async Task RunDueAsync(CancellationToken cancel)
    {
        await running.WaitAsync(cancel);
        try
        {
            foreach (OutputItem item in store.Due(time.GetUtcNow()))
            {
                cancel.ThrowIfCancellationRequested();
                PublishResult result = await PublishAsync(item, cancel);
                item.LastAttemptAt = time.GetUtcNow();
                switch (result.Outcome)
                {
                    case PublishOutcome.Published:
                        item.State = OutputState.Published;
                        item.LastError = null;
                        break;
                    case PublishOutcome.Failed:
                        item.State = OutputState.Failed;
                        item.Attempts++;
                        item.LastError = result.Error;
                        break;
                    default:
                        item.Attempts++;
                        item.LastError = result.Error;
                        item.NextAttemptAt = time.GetUtcNow() + RelayOutbox.RetryDelay(item.Attempts);
                        break;
                }

                store.Update(item);
            }
        }
        finally
        {
            running.Release();
        }
    }

    private async Task<PublishResult> PublishAsync(OutputItem item, CancellationToken cancel)
    {
        if (!channels.TryGetValue(item.ChannelName, out IOutputChannel? channel))
        {
            return PublishResult.RetryLater(ChannelMissing);
        }

        try
        {
            return await channel.PublishAsync(item.Record, cancel);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Any channel error must leave the item for a retry, never lose the decision.
        catch (Exception)
#pragma warning restore CA1031
        {
            return PublishResult.RetryLater(ChannelThrew);
        }
    }
}
