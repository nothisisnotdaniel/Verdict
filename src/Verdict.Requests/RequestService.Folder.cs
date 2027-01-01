using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Core.Relay;
using Verdict.Identity;

namespace Verdict.Requests;

/// <summary>Several programs on one data folder (docs/requests.md, "Two programs, one folder"). Every change takes the
/// identity lock, reads again what another program changed, applies the change to that and saves. The locks are always
/// taken in one order: <c>relay.lock</c> or <c>intake.lock</c>, then <c>identity.lock</c>, then the state lock
/// <c>gate</c>; the state lock is never held while waiting for another.</summary>
public sealed partial class RequestService
{
    private readonly string folder;
    private readonly RequestCommit commits;
    private readonly TimeSpan syncInterval;

    /// <summary>One relay poll of this service at a time: a poll asked for by hand waits for the one of the loop.
    /// </summary>
    private readonly SemaphoreSlim pollTurn = new(1, 1);

    /// <summary>The identity lock of the change under way; set and read under the state lock.</summary>
    private PeerStore.PeerLock? held;
    private bool requestFileUnreadable;
    private bool outboxFileUnreadable;
    private bool commitFileUnreadable;
    private bool settingsFileUnreadable;
    private int startChecks;
    private string? runningUrl;
    private Task? pollLoop;
    private Task? syncLoop;

    /// <summary>True while requests.json cannot be read or is gone since this app read or wrote it: nothing is saved
    /// over it and received messages stay on the relay.</summary>
    public bool RequestFileUnreadable
    {
        get
        {
            lock (gate)
            {
                return requestFileUnreadable;
            }
        }
    }

    /// <summary>As <see cref="RequestFileUnreadable"/>, for outbox.json.</summary>
    public bool OutboxFileUnreadable
    {
        get
        {
            lock (gate)
            {
                return outboxFileUnreadable;
            }
        }
    }

    /// <summary>True while a commit.json that another program left cannot be read or finished: nothing is saved and
    /// received messages stay on the relay.</summary>
    public bool CommitFileUnreadable
    {
        get
        {
            lock (gate)
            {
                return commitFileUnreadable;
            }
        }
    }

    /// <summary>How many loops with a check at <see cref="Start"/> (deadlines, intake) have finished that check, for
    /// tests: from then on only the clock and the relay start anything.</summary>
    internal int StartChecks => Volatile.Read(ref startChecks);

    /// <summary>The store of the request file, for tests that let a write fail.</summary>
    internal RequestStore Store => requestStore;

    /// <summary>The store of the settings file, for tests that let a write fail.</summary>
    internal SettingsStore SettingsFile => settingsStore;

    /// <summary>The commit of requests and messages, for tests that stop between its steps.</summary>
    internal RequestCommit Commits => commits;

    /// <summary>Takes over what another program saved in the data folder (the sync loop calls it every sync interval).
    /// It compares size and write time first, so without a change it reads and writes nothing. It also finishes a
    /// commit left by a program that ended, and polls the relay another program set.</summary>
    internal void SyncFolder()
    {
        bool changed;
        lock (gate)
        {
            changed = requestFileUnreadable
                || outboxFileUnreadable
                || commitFileUnreadable
                || settingsFileUnreadable
                || peerFileUnreadable
                || requestStore.LooksChanged
                || outbox.LooksChanged
                || outbox.HasUnsaved
                || settingsStore.LooksChanged
                || peerStore.LooksChanged
                || commits.Pending;
        }

        if (changed)
        {
            using FolderChange change = BeginChange();
            if (change.Refusal is null)
            {
                SaveRemembered();
            }
        }

        RestartPolling();
    }

    /// <summary>Takes the identity lock (waiting at most the lock wait, without the state lock), then the state lock,
    /// and reads again what changed on disk. With a <see cref="FolderChange.Refusal"/> nothing may be changed. Must be
    /// disposed on the same thread; that raises <see cref="Changed"/> when another program had changed something.
    /// </summary>
    /// <param name="before">Called under the state lock before anything is read again.</param>
    private FolderChange BeginChange(Action? before = null)
    {
        PeerStore.PeerLock taken;
        try
        {
            taken = peerStore.LockForChange(inviteReplyLockWait);
        }
        catch (Exception error) when (IsStoreError(error))
        {
            return new FolderChange(this, null, PeerRefusal(error, null));
        }

        return Enter(taken, before);
    }

    private FolderChange Enter(PeerStore.PeerLock taken, Action? before)
    {
        gate.Enter();
        try
        {
            held = taken;
            before?.Invoke();
            PeerBook known = book;
            if (!peerStore.ConvertsOlder && !ReloadPeers())
            {
                // Before Refresh, which finishes the commit of another program and so writes files.
                return new FolderChange(this, taken, FolderRefusal() ?? PeerStore.Invalid);
            }

            bool readable = Refresh(out bool changed);
            changed |= !ReferenceEquals(known, book);
            return new FolderChange(this, taken, readable ? null : SaveFailed) { Refreshed = changed };
        }
        catch
        {
            held = null;
            gate.Exit();
            taken.Dispose();
            throw;
        }
    }

    /// <summary>Finishes a commit another program left and reads every file whose bytes changed; false when the
    /// requests or the outbox could not be read (the state in memory stays). Called with both locks.</summary>
    private bool Refresh(out bool changed)
    {
        bool requestsChanged = false;
        bool outboxChanged = false;
        bool settingsChanged = false;
        bool committed = Reads(() => commits.Finish(held!));
        bool requestsRead = Reads(() => requestsChanged = ReloadRequests());
        bool outboxRead = Reads(() => outboxChanged = outbox.LoadIfChanged());
        changed = requestsChanged | outboxChanged;
        changed |= Flag(ref requestFileUnreadable, !requestsRead);
        changed |= Flag(ref outboxFileUnreadable, !outboxRead);
        // Finishing a commit reads the other two files too, so only without a fault there is it commit.json's.
        changed |= Flag(ref commitFileUnreadable, !committed && requestsRead && outboxRead);
        changed |= Flag(ref settingsFileUnreadable, !Reads(() => settingsChanged = ReloadSettings()));
        changed |= settingsChanged;
        PeerBook before = book;
        ReloadPeers();
        changed |= !ReferenceEquals(before, book);
        if (requestsChanged)
        {
            // The other program wrote the status files that belong to its change.
            contextStatuses = null;
        }

        return committed && requestsRead && outboxRead;
    }

    /// <summary>Why a service that does not convert contacts may not touch its folder as it is now, or null (always
    /// null for one that converts). It reads the folder, so it is asked before anything that would write a file or
    /// reach the relay, and it sets <see cref="PeerFileUnreadable"/>; a later read of a valid file clears that. A
    /// contacts file that is gone is <see cref="PeerStore.ContactsMissing"/> here.</summary>
    private string? FolderRefusal()
    {
        if (peerStore.Refusal() is not { } refusal)
        {
            return null;
        }

        lock (gate)
        {
            SetPeerFileUnreadable(true);
        }

        return string.Equals(refusal, PeerStore.Gone, StringComparison.Ordinal)
            ? PeerStore.ContactsMissing
            : refusal;
    }

    /// <summary>At the start, with both locks: converts contacts of an older version. When that fails, the old file
    /// stays and the next change of the contacts or the next start tries again.</summary>
    private void ConvertContacts()
    {
        try
        {
            if (peerStore.Convert(held!, OwnIdentity(settings.Name)) is { } converted)
            {
                TakeBook(converted);
            }
        }
        catch (Exception error) when (IsStoreError(error))
        {
            // Verdict still starts, with the contacts it has loaded.
        }
    }

    private static bool Reads(Action read)
    {
        try
        {
            read();
            return true;
        }
        catch (Exception error) when (IsStoreError(error))
        {
            return false;
        }
    }

    private static bool Flag(ref bool flag, bool value)
    {
        bool flipped = flag != value;
        flag = value;
        return flipped;
    }

    private bool ReloadRequests()
    {
        if (requestStore.LoadIfChanged() is not { } loaded)
        {
            return false;
        }

        try
        {
            CheckRecords(loaded);
        }
        catch (IdentityException)
        {
            requestStore.Forget();
            throw;
        }

        requests = loaded.ToList();
        return true;
    }

    private bool ReloadSettings()
    {
        if (settingsStore.LoadIfChanged() is not { } loaded)
        {
            return false;
        }

        if (loaded.RelayUrl is { } url && !TryRelayUrl(url, out _))
        {
            throw settingsStore.Refuse();
        }

        TakeSettings(loaded);
        return true;
    }

    /// <summary>Takes <paramref name="next"/> as the settings; another relay URL starts at
    /// <see cref="RelayState.Checking"/>.</summary>
    private void TakeSettings(VerdictSettings next)
    {
        if (!string.Equals(settings.RelayUrl, next.RelayUrl, StringComparison.Ordinal))
        {
            relayState = RelayState.Checking;
            lastContact = null;
        }

        settings = next;
    }

    private void CheckRecords(IReadOnlyList<StoredRequest> loaded)
    {
        foreach (StoredRequest stored in loaded)
        {
            try
            {
                DecisionRequest.FromRecord(stored.Record, time);
            }
            catch (DecisionException)
            {
                throw new IdentityException("The request file is not valid.");
            }
        }
    }

    private void SaveRemembered()
    {
        try
        {
            outbox.SaveRemembered(held!);
        }
        catch (Exception error) when (IsStoreError(error))
        {
            // Tried again at the next sync.
        }
    }

    /// <summary>The outbox items to send now, read from disk after finishing a commit another program left; none while
    /// the folder is refused (<see cref="FolderRefusal"/>).</summary>
    internal IReadOnlyList<OutboxItem> DueItems(DateTimeOffset now)
    {
        if (FolderRefusal() is not null)
        {
            return [];
        }

        if (commits.Pending)
        {
            using FolderChange change = BeginChange();
        }

        return outbox.Due(now);
    }

    /// <summary>Saves what the relay said about <paramref name="item"/>. When the folder stays in use the store
    /// remembers it, so this app does not send the item again, and this throws.</summary>
    internal void UpdateItem(OutboxItem item)
    {
        outbox.Remember(item);
        using (PeerStore.PeerLock taken = peerStore.LockForChange(OutboxLockWait))
        {
            outbox.SaveRemembered(taken);
        }

        RaiseChanged();
    }

    /// <summary>The turn for one relay poll: after this service's own poll under way, one try for
    /// <c>relay.lock</c>; null when another program polls and while the folder is refused
    /// (<see cref="FolderRefusal"/>).</summary>
    private async Task<IDisposable?> TakePollTurn(CancellationToken cancel)
    {
        await pollTurn.WaitAsync(cancel);
        FolderLock? relay = null;
        try
        {
            if (FolderRefusal() is not null)
            {
                return null;
            }

            relay = FolderLock.TryTake(folder, FolderLock.Relay);
            return relay is null ? null : new PollTurn(relay, pollTurn);
        }
        finally
        {
            if (relay is null)
            {
                pollTurn.Release();
            }
        }
    }

    /// <summary>Starts the poll loop for the relay URL of now when it is not running for it already; the new loop
    /// waits for the end of the old one. Nothing before <see cref="Start"/> and after <see cref="Stop"/>.</summary>
    private void RestartPolling()
    {
        lock (gate)
        {
            if (!started || string.Equals(runningUrl, settings.RelayUrl, StringComparison.Ordinal))
            {
                return;
            }

            running?.Cancel();
            running?.Dispose();
            running = null;
            runningUrl = settings.RelayUrl;
            if (CurrentPoller() is not { } current)
            {
                return;
            }

            running = new CancellationTokenSource();
            CancellationToken token = running.Token;
            Task before = pollLoop ?? Task.CompletedTask;
            pollLoop = Task.Run(
                async () =>
                {
                    await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    await current.RunAsync(token);
                },
                CancellationToken.None);
        }
    }

    private sealed class PollTurn : IDisposable
    {
        private readonly FolderLock relay;
        private readonly SemaphoreSlim turn;

        public PollTurn(FolderLock relay, SemaphoreSlim turn)
        {
            this.relay = relay;
            this.turn = turn;
        }

        public void Dispose()
        {
            relay.Dispose();
            turn.Release();
        }
    }

    /// <summary>A change under way (<see cref="BeginChange"/>); without a lock only its refusal.</summary>
    private sealed class FolderChange : IDisposable
    {
        private readonly RequestService service;
        private readonly PeerStore.PeerLock? taken;

        public FolderChange(RequestService service, PeerStore.PeerLock? taken, string? refusal)
        {
            this.service = service;
            this.taken = taken;
            Refusal = refusal;
        }

        /// <summary>Why nothing may be changed (<see cref="FolderInUse"/>, <see cref="SaveFailed"/> or the text of
        /// <see cref="FolderRefusal"/>), or null.</summary>
        public string? Refusal { get; }

        /// <summary>True when the state in memory changed because another program had saved something.</summary>
        public bool Refreshed { get; init; }

        public void Dispose()
        {
            if (taken is null)
            {
                return;
            }

            service.held = null;
            service.gate.Exit();
            taken.Dispose();
            if (Refreshed)
            {
                service.RaiseChanged();
            }
        }
    }
}
