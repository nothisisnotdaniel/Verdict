namespace Verdict.Core.Relay;

/// <summary>Polls the own mailbox at an interval (default 60 s): fetches, hands each message to the inbox, deletes
/// it from the relay only once the inbox accepted it, then sends the outbox items that are due. A failed poll is
/// counted and the next one runs as planned; cancellation stops it.</summary>
public sealed class RelayPoller
{
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(60);

    private readonly RelayClient client;
    private readonly IRelayInbox inbox;
    private readonly RelayOutbox outbox;
    private readonly TimeProvider time;
    private readonly TimeSpan interval;
    private int completedPolls;
    private int failedPolls;

    public RelayPoller(RelayClient client, IRelayInbox inbox, RelayOutbox outbox, TimeProvider time)
        : this(client, inbox, outbox, time, DefaultInterval)
    {
    }

    public RelayPoller(RelayClient client, IRelayInbox inbox, RelayOutbox outbox, TimeProvider time, TimeSpan interval)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(inbox);
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(time);
        if (interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval), "The poll interval must be positive.");
        }

        this.client = client;
        this.inbox = inbox;
        this.outbox = outbox;
        this.time = time;
        this.interval = interval;
    }

    public TimeSpan Interval => interval;

    /// <summary>Raised once at the end of every finished poll (never for a cancelled one): true when the poll reached
    /// the relay (its fetch succeeded or at least one outbox item was delivered), false otherwise. Raised on the
    /// polling thread.</summary>
    public event Action<bool>? PollFinished;

    /// <summary>Polls finished so far, failed or not.</summary>
    public int CompletedPolls => Volatile.Read(ref completedPolls);

    /// <summary>Polls in which the fetch, a delete or the outbox failed.</summary>
    public int FailedPolls => Volatile.Read(ref failedPolls);

    /// <summary>Polls now and then once per interval until <paramref name="cancel"/> is cancelled; then it
    /// returns.</summary>
    public async Task RunAsync(CancellationToken cancel)
    {
        using PeriodicTimer timer = new(interval, time);
        try
        {
            do
            {
                await PollOnceAsync(cancel);
            }
            while (await timer.WaitForNextTickAsync(cancel));
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // Stopped.
        }
    }

    /// <summary>One poll: fetch and hand over, delete what was accepted, then send due outbox items.</summary>
    public async Task PollOnceAsync(CancellationToken cancel)
    {
        bool failed = false;
        bool reached = false;
        try
        {
            IReadOnlyList<RelayMessage> messages = await client.FetchAsync(cancel);
            reached = true;
            foreach (RelayMessage message in messages)
            {
                if (!await AcceptedAsync(message, cancel))
                {
                    continue;
                }

                try
                {
                    await client.DeleteAsync(message.Id, cancel);
                }
                catch (RelayException)
                {
                    failed = true;
                }
            }
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancel.IsCancellationRequested)
        {
            failed = true;
        }

        try
        {
            await outbox.SendDueAsync(() => reached = true, cancel);
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancel.IsCancellationRequested)
        {
            failed = true;
        }

        if (failed)
        {
            Interlocked.Increment(ref failedPolls);
        }

        Interlocked.Increment(ref completedPolls);
        try
        {
            PollFinished?.Invoke(reached);
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancel.IsCancellationRequested)
        {
            // A failing subscriber does not stop polling; the next poll runs as planned.
        }
    }

    private async Task<bool> AcceptedAsync(RelayMessage message, CancellationToken cancel)
    {
        try
        {
            return await inbox.AcceptAsync(message, cancel);
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancel.IsCancellationRequested)
        {
            return false;
        }
    }
}
