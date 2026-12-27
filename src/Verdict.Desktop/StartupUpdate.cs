using Verdict.Identity;

namespace Verdict.Desktop;

/// <summary>
/// The update loop (docs/update.md): with updates on, it checks the effective channel's feed now and then every
/// interval on the clock; when a newer version is found it downloads it and has it put in place once the app closes,
/// and checks no more in this run. A copy that is not installed is checked once and then left alone. With updates
/// off it calls nothing (no request leaves the machine) and waits for a settings change. Each check ends in one
/// <see cref="UpdateOutcome"/>, handed to the record callback (the update log) and then to
/// <see cref="UpdateStatus"/>. A failure becomes a failed outcome and the next interval tries again; nothing here
/// throws to the app or blocks it.
/// </summary>
internal sealed class StartupUpdate
{
    private readonly Func<UpdateChannel, IUpdateSource> sources;
    private readonly Func<UpdateSettings> settings;
    private readonly UpdateStatus status;
    private readonly Action<UpdateOutcome> record;
    private readonly TimeProvider time;
    private readonly string version;
    private readonly Lock gate = new();
    private TaskCompletionSource wake = NewWake();
    private IUpdateSource? source;
    private UpdateChannel? sourceChannel;
    private int waits;

    /// <param name="sources">Makes the source of a channel; called again only when the effective channel
    /// changes (or the last call threw).</param>
    /// <param name="settings">The current update settings; read before each check and after each wake.</param>
    /// <param name="version">The running version (<see cref="UpdateChannels.CurrentVersion"/>).</param>
    public StartupUpdate(
        Func<UpdateChannel, IUpdateSource> sources, Func<UpdateSettings> settings, UpdateStatus status,
        Action<UpdateOutcome> record, TimeProvider time, string version)
    {
        this.sources = sources;
        this.settings = settings;
        this.status = status;
        this.record = record;
        this.time = time;
        this.version = version;
    }

    /// <summary>How often the loop has started to wait on the clock (a timer is set when this rises): tests wait for
    /// it before they move the fake clock.</summary>
    public int Waits => Volatile.Read(ref waits);

    /// <summary>Runs the loop on a pool thread until <paramref name="stop"/>; returns at once. The task never
    /// fails.</summary>
    public Task Start(CancellationToken stop)
    {
        return Task.Run(() => RunAsync(stop), CancellationToken.None);
    }

    /// <summary>The update settings changed: ends the current wait, so the loop reads them again and, when on, checks
    /// at once.</summary>
    public void SettingsChanged()
    {
        lock (gate)
        {
            wake.TrySetResult();
        }
    }

    private static TaskCompletionSource NewWake()
    {
        return new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private async Task RunAsync(CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                Task woken;
                lock (gate)
                {
                    if (wake.Task.IsCompleted)
                    {
                        wake = NewWake();
                    }

                    woken = wake.Task;
                }

                UpdateSettings current = settings();
                if (!current.Enabled)
                {
                    await woken.WaitAsync(stop).ConfigureAwait(false);
                    continue;
                }

                UpdateChannel channel = UpdateChannels.Effective(UpdateChannels.FromSetting(current.Channel), version);
                UpdateOutcome outcome = await CheckAsync(channel, stop).ConfigureAwait(false);
                Publish(outcome);
                if (outcome.Kind is UpdateResultKind.Downloaded or UpdateResultKind.NotInstalled)
                {
                    return;
                }

                // A change saved during the check has completed the wake: start a fresh one, then check again at once
                // only when the settings now differ from the ones this check used.
                lock (gate)
                {
                    if (wake.Task.IsCompleted)
                    {
                        wake = NewWake();
                    }

                    woken = wake.Task;
                }

                if (!settings().SameAs(current))
                {
                    continue;
                }

                using CancellationTokenSource waiting = CancellationTokenSource.CreateLinkedTokenSource(stop);
                Task delay = Task.Delay(TimeSpan.FromHours(current.IntervalHours), time, waiting.Token);
                Interlocked.Increment(ref waits);
                await Task.WhenAny(delay, woken).WaitAsync(stop).ConfigureAwait(false);
                await waiting.CancelAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
        catch (Exception)
        {
            // Never reaches the app; the next start runs the loop again.
        }
    }

    private async Task<UpdateOutcome> CheckAsync(UpdateChannel channel, CancellationToken stop)
    {
        try
        {
            if (source is null || sourceChannel != channel)
            {
                source = null;
                source = sources(channel);
                sourceChannel = channel;
            }

            if (!source.IsInstalled)
            {
                return new UpdateOutcome(Now(), version, UpdateResultKind.NotInstalled, null, null);
            }

            if (!await source.CheckAsync().WaitAsync(stop).ConfigureAwait(false))
            {
                return new UpdateOutcome(Now(), version, UpdateResultKind.NoNewer, null, null);
            }

            await source.DownloadAsync().WaitAsync(stop).ConfigureAwait(false);
            source.ApplyOnExit();
            return new UpdateOutcome(Now(), version, UpdateResultKind.Downloaded, source.FoundVersion, null);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            return UpdateOutcome.Failure(Now(), version, error);
        }
    }

    private void Publish(UpdateOutcome outcome)
    {
        try
        {
            record(outcome);
        }
        catch (Exception)
        {
            // The log is best effort; the outcome is still shown.
        }

        status.Last = outcome;
    }

    private DateTimeOffset Now()
    {
        return time.GetUtcNow();
    }
}
