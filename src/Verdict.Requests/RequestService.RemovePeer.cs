using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Identity;

namespace Verdict.Requests;

/// <summary>Removing a peer (docs/requests.md, "Removing a peer"): refused while an open request of this instance needs
/// the peer; the open requests the peer sent end here until it is added again.</summary>
public sealed partial class RequestService
{
    /// <summary>The peer decides or is consulted in an open request of this instance
    /// (<see cref="RemovePeerResult.Blocking"/>).</summary>
    public const string PeerInOpenRequests =
        "This peer takes part in open requests of yours. Withdraw or decide them first, then remove the peer.";

    /// <summary>Removes the peer <paramref name="id"/> from the peers.json on disk and takes that book; its name stays
    /// in <see cref="PeerBook.Removed"/>. The check for open requests and the removal run under one hold of the
    /// identity lock, on the files as they are then, so no other program can send the peer a request in between.
    /// Refusals: <see cref="FolderInUse"/> when another program holds the lock past the wait, <see cref="SaveFailed"/>
    /// when peers.json, requests.json or outbox.json cannot be read or peers.json cannot be written,
    /// <see cref="PeerUnknown"/> (also for the own id), and <see cref="PeerInOpenRequests"/> with the requests. A
    /// request whose <see cref="DeadlineOutcome.CloseUndecided"/> deadline is due does not block: when nothing else
    /// does, it is closed first, as <see cref="CheckDeadlines"/> would, and stays closed when saving peers.json fails
    /// afterwards. Otherwise a refusal changes nothing. The peer is not told. The wait for the lock runs on the
    /// caller's thread but outside the state lock; the pages call <see cref="RemovePeerAsync"/>.</summary>
    public RemovePeerResult RemovePeer(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        PeerStore.PeerLock taken;
        try
        {
            taken = peerStore.LockForChange(peerStore.LockWait);
        }
        catch (Exception error) when (IsStoreError(error))
        {
            return Outcome(PeerRefusal(error, null));
        }

        return RemoveHeld(taken, id);
    }

    /// <summary>As <see cref="RemovePeer"/>, but only one try for the identity lock runs on the caller's thread: with
    /// the lock free the task is completed on return; while another program holds it, the wait runs on the thread
    /// pool and the task completes when the change ends.</summary>
    public Task<RemovePeerResult> RemovePeerAsync(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        PeerStore.PeerLock taken;
        try
        {
            taken = peerStore.LockForChange(TimeSpan.Zero);
        }
        catch (IdentityException error) when (IsInUse(error) && peerStore.LockWait > TimeSpan.Zero)
        {
            return Task.Run(() => RemovePeer(id));
        }
        catch (Exception error) when (IsStoreError(error))
        {
            return Task.FromResult(Outcome(PeerRefusal(error, null)));
        }

        return Task.FromResult(RemoveHeld(taken, id));
    }

    /// <summary>The removal under the identity lock <paramref name="taken"/>, which it releases.</summary>
    private RemovePeerResult RemoveHeld(PeerStore.PeerLock taken, string id)
    {
        RemovePeerResult result;
        using (FolderChange change = Enter(taken, null))
        {
            result = change.Refusal is not null || peerFileUnreadable
                ? Outcome(change.Refusal ?? SaveFailed)
                : RemoveKnown(id);
        }

        if (result.Refusal is null)
        {
            RaiseChanged();
        }

        return result;
    }

    private RemovePeerResult RemoveKnown(string id)
    {
        PublicIdentity? peer = book.Peers.FirstOrDefault(known => string.Equals(
            ParticipantId.FromSigningKey(known.SigningKey).Value, id, StringComparison.Ordinal));
        if (peer is null)
        {
            return Outcome(PeerUnknown);
        }

        ParticipantId participant = ParticipantId.FromSigningKey(peer.SigningKey);
        List<StoredRequest> open = requests
            .Where(stored => stored.Record.Asker == own
                && stored.Record.Status == RequestStatus.Open
                && (stored.Record.Deciders.Contains(participant) || stored.Record.Consulted.Contains(participant)))
            .OrderByDescending(stored => stored.At)
            .ToList();
        List<BlockingRequest> blocking = open
            .Where(stored => !ClosedByDeadline(stored))
            .Select(stored => new BlockingRequest { Key = KeyOf(stored), Question = stored.Record.Question })
            .ToList();
        if (blocking.Count > 0)
        {
            return new RemovePeerResult { Refusal = PeerInOpenRequests, Blocking = blocking };
        }

        // Before the removal: the closing update is sealed to the peer too.
        foreach (StoredRequest due in open)
        {
            string? failed = ApplyDueDeadline(due, out _);
            if (failed is not null)
            {
                return Outcome(failed);
            }
        }

        return Outcome(ChangeHeld(held!, current => current.Remove(peer.SigningKey)));
    }

    private static RemovePeerResult Outcome(string? refusal)
    {
        return new RemovePeerResult { Refusal = refusal, Blocking = [] };
    }

    /// <summary>True when the clock has reached a deadline that closes the request as undecided.</summary>
    private bool ClosedByDeadline(StoredRequest stored)
    {
        return stored.Record.Deadline is { } deadline
            && stored.Record.DeadlineOutcome == DeadlineOutcome.CloseUndecided
            && deadline <= time.GetUtcNow();
    }

    /// <summary>Why the received open request ended here, or null when it did not: its proposer is no peer
    /// (<see cref="EndedPeerRemoved"/>), or was removed earlier and is a peer again; for both,
    /// <see cref="EndedDeadlinePassed"/> when its deadline has closed it. The update that says so was refused while
    /// the proposer was no peer, so the stored copy still reads as open; it is not changed.</summary>
    private string? EndedText(StoredRequest stored)
    {
        if (stored.Record.Asker == own || stored.Record.Status != RequestStatus.Open)
        {
            return null;
        }

        bool known = PeerOf(stored.Record.Asker) is not null;
        if (known && RemovedOf(stored.Record.Asker) is null)
        {
            return null;
        }

        if (ClosedByDeadline(stored))
        {
            return EndedDeadlinePassed;
        }

        return known ? null : EndedPeerRemoved;
    }

    /// <summary>Takes <paramref name="next"/>, the book on disk, as the peer book; the note on an accepted invite goes
    /// when its peer is gone. Called under the state lock.</summary>
    private void TakeBook(PeerBook next)
    {
        book = next;
        if (inviteAcceptedKey is not null && next.Find(inviteAcceptedKey) is null)
        {
            ClearInviteAccepted();
        }
    }
}
