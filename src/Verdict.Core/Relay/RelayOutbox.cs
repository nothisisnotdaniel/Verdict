namespace Verdict.Core.Relay;

/// <summary>Sends sealed blobs and keeps the ones the relay has not taken yet as "not yet delivered". A retry waits
/// 30 s after the first failed attempt and doubles each time, capped at 1 h; 400 and 413 fail the item for
/// good.</summary>
public sealed class RelayOutbox
{
    public static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan MaxRetry = TimeSpan.FromHours(1);

    private readonly RelayClient client;
    private readonly IOutboxStore store;
    private readonly TimeProvider time;
    private readonly SemaphoreSlim sending = new(1, 1);

    public RelayOutbox(RelayClient client, IOutboxStore store, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(time);
        this.client = client;
        this.store = store;
        this.time = time;
    }

    /// <summary>The wait after <paramref name="attempts"/> failed attempts: 30 s, 60 s, 120 s ... at most
    /// 1 h.</summary>
    public static TimeSpan RetryDelay(int attempts)
    {
        if (attempts < 1)
        {
            return TimeSpan.Zero;
        }

        int doublings = Math.Min(attempts - 1, 16);
        TimeSpan delay = FirstRetry * Math.Pow(2, doublings);
        return delay > MaxRetry ? MaxRetry : delay;
    }

    /// <summary>Adds a blob for a recipient; it is sent with the next <see cref="SendDueAsync"/>.</summary>
    public OutboxItem Enqueue(string id, byte[] recipientKey, byte[] blob)
    {
        RelayClient.MailboxOf(recipientKey);
        OutboxItem item = new(id, recipientKey, blob, time.GetUtcNow());
        store.Add(item);
        return item;
    }

    /// <summary>Tries every item whose attempt is due; one run at a time.</summary>
    public Task SendDueAsync(CancellationToken cancel)
    {
        return SendDueAsync(() => { }, cancel);
    }

    /// <summary><see cref="SendDueAsync(CancellationToken)"/> that calls <paramref name="delivered"/> once for each
    /// item the relay took (the poller counts them as contact with the relay).</summary>
    internal async Task SendDueAsync(Action delivered, CancellationToken cancel)
    {
        await sending.WaitAsync(cancel);
        try
        {
            foreach (OutboxItem item in store.Due(time.GetUtcNow()))
            {
                RelayPostResult result = await client.PostAsync(item.RecipientKey, item.Blob, cancel);
                item.LastStatusCode = result.StatusCode;
                switch (result.Outcome)
                {
                    case RelayPostOutcome.Delivered:
                        item.State = OutboxState.Delivered;
                        item.MessageId = result.MessageId;
                        break;
                    case RelayPostOutcome.Rejected:
                        item.State = OutboxState.Failed;
                        break;
                    default:
                        item.Attempts++;
                        item.NextAttemptAt = time.GetUtcNow() + RetryDelay(item.Attempts);
                        break;
                }

                store.Update(item);
                if (item.State == OutboxState.Delivered)
                {
                    delivered();
                }
            }
        }
        finally
        {
            sending.Release();
        }
    }
}
