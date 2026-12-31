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
    private readonly Func<CancellationToken, Task<IDisposable?>>? takeTurn;
    private int completedPolls;
    private int failedPolls;

    public RelayPoller(RelayClient client, IRelayInbox inbox, RelayOutbox outbox, TimeProvider time)
        : this(client, inbox, outbox, time, DefaultInterval)
    {
    }

    public RelayPoller(RelayClient client, IRelayInbox inbox, RelayOutbox outbox, TimeProvider time, TimeSpan interval)
        : this(client, inbox, outbox, time, interval, null)
    {
    }

    /// <param name="takeTurn">Called before each poll, so that only one of several programs with the same identity
    /// polls at a time: it returns what the poll disposes at its end, or null when another program polls now. That
    /// poll is skipped: it reaches no relay, counts neither as finished nor as failed and raises nothing. When it
    /// throws, the poll failed. Null: every poll runs.</param>
    public RelayPoller(
        RelayClient client,
        IRelayInbox inbox,
        RelayOutbox outbox,
        TimeProvider time,
        TimeSpan interval,
        Func<CancellationToken, Task<IDisposable?>>? takeTurn)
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
        this.takeTurn = takeTurn;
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
        if (takeTurn is null)
        {
            await PollAsync(cancel);
            return;
        }

        IDisposable? turn;
        try
        {
            turn = await takeTurn(cancel);
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancel.IsCancellationRequested)
        {
            Finish(true, false, cancel);
            return;
        }

        if (turn is null)
        {
            return;
        }

        using (turn)
        {
            await PollAsync(cancel);
        }
    }

    private async Task PollAsync(CancellationToken cancel)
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

        Finish(failed, reached, cancel);
    }

    private void Finish(bool failed, bool reached, CancellationToken cancel)
    {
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
