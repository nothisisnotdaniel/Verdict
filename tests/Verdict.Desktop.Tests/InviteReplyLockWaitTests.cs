using Verdict.Core.Identity;
using Verdict.Core.Relay;
using Verdict.Core.Tests.Identity;
using Verdict.Identity;
using Verdict.Tests.Shared;

namespace Verdict.Desktop.Tests;

/// <summary>Job 965: an <c>invite-reply</c> that finds the identity lock busy on its one try under the state lock
/// waits for it up to <see cref="RequestService.InviteReplyLockWait"/> with the state lock released, so UI peer changes
/// that hold the lock around every poll no longer delay the reply for ever. The lock is held by the test
/// (<see cref="Network.HoldLock"/>), as a UI peer change or another program holds it; the inviter's
/// <see cref="PeerStore.LockBusyCount"/> shows when the poller is in its wait. Tests that release the lock during
/// the wait pass a wait far longer than <see cref="Wait.Limit"/>, so it never ends by timing out on a slow
/// machine.</summary>
public sealed class InviteReplyLockWaitTests : IDisposable
{
    private static readonly TimeSpan LongWait = TimeSpan.FromSeconds(60);

    private readonly Network net = new();

    public void Dispose()
    {
        net.Dispose();
    }

    // AC-1: a "UI peer change" holds the identity lock at the start of every poll and ends while the poller waits;
    // the reply is applied within one poll (before job 965 it lost every poll).
    [Fact]
    public async Task UiChangesHoldTheLockOnEveryPoll_ReplyIsAppliedWithinBoundedPolls()
    {
        const int MaxPolls = 3;
        PeerStore store = net.PatientPeers("Alice");
        VerdictApp alice = net.Open("Alice", 1, peerStore: store, inviteReplyLockWait: LongWait);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(await alice.CreateInviteAsync());
        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));
        await bob.PollOnceAsync(CancellationToken.None);

        int polls = 0;
        while (alice.Peers.Count == 0 && polls < MaxPolls)
        {
            polls++;
            int busyBefore = store.LockBusyCount;
            Task polling;
            using (net.HoldLock("Alice"))
            {
                polling = Task.Run(() => alice.PollOnceAsync(CancellationToken.None));
                // The first try found the lock busy and the bounded wait goes on: the UI change ends now.
                Waits.Until(() => store.LockBusyCount >= busyBefore + 2, "the poller waits for the identity lock");
            }

            Waits.Until(() => polling.IsCompleted, "the poll ends after the UI change released the lock");
            await polling;
        }

        Assert.Equal(1, polls);
        PeerView peer = Assert.Single(alice.Peers);
        Assert.Equal(bob.OwnId, peer.Id);
        Assert.True(peer.Verified);
        Assert.Null(alice.Invite);
        Assert.Equal("Bob", alice.InviteAcceptedBy);
        Assert.Equal(0, alice.RefusedCount);
        Assert.Empty(await RelayFor("Alice").FetchAsync(CancellationToken.None));
    }

    // AC-2: while the poller waits for the identity lock, the state lock is free and Receive has not returned.
    [Fact]
    public async Task WhileThePollerWaits_TheStateLockIsFree_ThenTheReplyIsApplied()
    {
        PeerStore store = net.PatientPeers("Alice");
        VerdictApp alice = net.Open("Alice", 1, peerStore: store, inviteReplyLockWait: LongWait);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(await alice.CreateInviteAsync());
        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));
        await bob.PollOnceAsync(CancellationToken.None);
        RelayMessage waiting = Assert.Single(await RelayFor("Alice").FetchAsync(CancellationToken.None));
        int changes = 0;
        alice.Changed += () => Interlocked.Increment(ref changes);

        Task<bool> receiving;
        using (net.HoldLock("Alice"))
        {
            receiving = Task.Run(() => alice.Service.Receive(waiting));

            Waits.Until(() => store.LockBusyCount >= 2, "the poller waits for the identity lock");
            AssertStateLockFree(alice);
            Assert.Empty(alice.Peers);
            Assert.NotNull(alice.Invite);
            Assert.False(receiving.IsCompleted);
            Assert.Equal(0, Volatile.Read(ref changes));
        }

        Waits.Until(() => receiving.IsCompleted, "Receive ends after the lock is released");
        Assert.True(await receiving);
        Assert.Equal(bob.OwnId, Assert.Single(alice.Peers).Id);
        Assert.Null(alice.Invite);
        Assert.Equal(1, Volatile.Read(ref changes));
    }

    // AC-5: the app's own limit (2 s); a lock held past it leaves everything unchanged, and a later poll with the
    // lock free applies the reply once.
    [Fact]
    public async Task LockHeldPastTheWait_ReceiveFalse_NothingChanged_LaterPollAppliesOnce()
    {
        Assert.Equal(TimeSpan.FromSeconds(2), RequestService.InviteReplyLockWait);
        PeerStore store = net.PatientPeers("Alice");
        VerdictApp alice = net.Open("Alice", 1, peerStore: store);
        VerdictApp bob = net.Open("Bob", 2);
        VerdictApp carol = net.Open("Carol", 3);
        Assert.Null(alice.AddPeer(carol.OwnCard!));
        Assert.Null(await alice.CreateInviteAsync());
        string code = alice.Invite!.Code;
        Assert.Null(await bob.AcceptInviteAsync(code));
        await bob.PollOnceAsync(CancellationToken.None);
        RelayMessage waiting = Assert.Single(await RelayFor("Alice").FetchAsync(CancellationToken.None));
        byte[] before = File.ReadAllBytes(PeersFile("Alice"));
        int changes = 0;
        alice.Changed += () => Interlocked.Increment(ref changes);

        bool taken;
        using (net.HoldLock("Alice"))
        {
            taken = alice.Service.Receive(waiting);
            // More than one try: it waited, then gave up while the lock was still held.
            Assert.True(store.LockBusyCount >= 2);
        }

        Assert.False(taken);
        Assert.Equal(before, File.ReadAllBytes(PeersFile("Alice")));
        Assert.Equal(carol.OwnId, Assert.Single(alice.Peers).Id);
        Assert.Equal(code, alice.Invite!.Code);
        Assert.Null(alice.InviteAcceptedBy);
        Assert.Equal(0, alice.RefusedCount);
        Assert.Equal(0, Volatile.Read(ref changes));
        RelayMessage kept = Assert.Single(await RelayFor("Alice").FetchAsync(CancellationToken.None));
        Assert.Equal(waiting.Id, kept.Id);

        await alice.PollOnceAsync(CancellationToken.None);

        Assert.Equal(2, alice.Peers.Count);
        Assert.Single(alice.Peers, peer => peer.Id == bob.OwnId && peer.Verified);
        Assert.Null(alice.Invite);
        Assert.Equal(0, alice.RefusedCount);
        Assert.Empty(await RelayFor("Alice").FetchAsync(CancellationToken.None));
    }

    // AC-6: with the lock free the reply is applied in the first poll, with no busy try and no wait.
    [Fact]
    public async Task LockFree_ReplyAppliedInTheFirstPoll_NoWait()
    {
        PeerStore store = net.PatientPeers("Alice");
        VerdictApp alice = net.Open("Alice", 1, peerStore: store);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(await alice.CreateInviteAsync());
        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));
        await bob.PollOnceAsync(CancellationToken.None);

        await alice.PollOnceAsync(CancellationToken.None);

        PeerView peer = Assert.Single(alice.Peers);
        Assert.Equal(bob.OwnId, peer.Id);
        Assert.True(peer.Verified);
        Assert.Null(alice.Invite);
        Assert.Equal(0, store.LockBusyCount);
        Assert.Empty(await RelayFor("Alice").FetchAsync(CancellationToken.None));
    }

    // AC-7: a reply taken after the wait and then replayed is refused as before: the peer is added once and the
    // invite used up once.
    [Fact]
    public async Task ReplyReplayedAfterTheWaitedApply_IsRefused_PeerAddedOnce()
    {
        PeerStore store = net.PatientPeers("Alice");
        VerdictApp alice = net.Open("Alice", 1, peerStore: store, inviteReplyLockWait: LongWait);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(await alice.CreateInviteAsync());
        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));
        await bob.PollOnceAsync(CancellationToken.None);
        RelayMessage waiting = Assert.Single(await RelayFor("Alice").FetchAsync(CancellationToken.None));

        Task<bool> receiving;
        using (net.HoldLock("Alice"))
        {
            receiving = Task.Run(() => alice.Service.Receive(waiting));
            Waits.Until(() => store.LockBusyCount >= 2, "the poller waits for the identity lock");
        }

        Waits.Until(() => receiving.IsCompleted, "Receive ends after the lock is released");
        Assert.True(await receiving);
        byte[] after = File.ReadAllBytes(PeersFile("Alice"));
        Assert.Equal(0, alice.RefusedCount);

        Assert.True(alice.Service.Receive(waiting));

        Assert.Equal(bob.OwnId, Assert.Single(alice.Peers).Id);
        Assert.Null(alice.Invite);
        Assert.Equal(1, alice.RefusedCount);
        Assert.Equal(after, File.ReadAllBytes(PeersFile("Alice")));
    }

    /// <summary>The state lock is free: <see cref="VerdictApp.Peers"/> and <see cref="VerdictApp.Find"/>, which take
    /// it, complete on another thread.</summary>
    private static void AssertStateLockFree(VerdictApp app)
    {
        Task<IReadOnlyList<PeerView>> peers = Task.Run(() => app.Peers);
        Task<RequestView?> found = Task.Run(() => app.Find("no such request"));
        Waits.Until(() => peers.IsCompleted && found.IsCompleted, "Peers and Find complete on another thread");
        Assert.Null(found.Result);
    }

    private string PeersFile(string name)
    {
        return Path.Combine(net.FolderOf(name), PeerStore.FileName);
    }

    private RelayClient RelayFor(string name)
    {
        return net.ClientFor(KeysOf(name));
    }

    private InstanceKeys KeysOf(string name)
    {
        return new KeyStore(Instances.Curve, new FixedRandomSource(99)).LoadOrCreate(net.FolderOf(name));
    }
}
