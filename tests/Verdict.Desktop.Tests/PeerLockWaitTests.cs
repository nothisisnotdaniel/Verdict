using AngleSharp.Dom;
using Bunit;
using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Core.Relay;
using Verdict.Core.Tests.Identity;
using Verdict.Identity;
using Verdict.Tests.Shared;

namespace Verdict.Desktop.Tests;

/// <summary>Job 814: a peer change waits for the identity lock off the caller's thread and outside the state lock,
/// the Peers page shows the clicked button busy meanwhile, and a lock held past the wait gives
/// <see cref="VerdictApp.FolderInUse"/>. The lock is held by the test (<see cref="Network.HoldLock"/>); a long-wait
/// store (<see cref="Network.PatientPeers"/>) keeps a change pending until the test releases it, a zero-wait store
/// (<see cref="Network.ImpatientPeers"/>) makes it time out at once.</summary>
public sealed class PeerLockWaitTests : IDisposable
{
    private const string InUseGerman = "Der Datenordner wird von einem anderen Programm verwendet.";

    private readonly Network net = new();
    private readonly Pages pages = new();

    public void Dispose()
    {
        pages.Dispose();
        net.Dispose();
    }

    // AC-6: the app's text is the lock's own text.
    [Fact]
    public void FolderInUse_IsTheLockText()
    {
        Assert.Equal(IdentityLock.InUse, VerdictApp.FolderInUse);
        Assert.Equal("The data folder is in use by another program.", VerdictApp.FolderInUse);
    }

    // AC-4
    [Fact]
    public async Task AddPeerAsync_LockHeld_WaitsOffTheStateLock_ThenAdds()
    {
        PeerStore store = net.PatientPeers("Alice");
        VerdictApp alice = net.Open("Alice", 1, peerStore: store);
        VerdictApp bob = net.Open("Bob", 2);
        int changes = 0;
        alice.Changed += () => Interlocked.Increment(ref changes);

        Task<string?> adding;
        using (net.HoldLock("Alice"))
        {
            adding = alice.AddPeerAsync(bob.OwnCard!);

            Assert.False(adding.IsCompleted);
            AssertStateLockFree(alice);
            Waits.Until(() => store.LockBusyCount >= 2, "the wait for the lock goes on");
            Assert.False(adding.IsCompleted);
            Assert.Empty(alice.Peers);
            Assert.Equal(0, Volatile.Read(ref changes));
        }

        Waits.Until(() => adding.IsCompleted, "the add ends after the lock is released");
        Assert.Null(await adding);
        Assert.Equal(bob.OwnId, Assert.Single(alice.Peers).Id);
        Assert.Contains(bob.OwnId, ParticipantsInFile("Alice"));
        Waits.Until(() => Volatile.Read(ref changes) >= 1, "Changed is raised");
    }

    // AC-4
    [Fact]
    public async Task SetPeerVerifiedAsync_LockHeld_WaitsOffTheStateLock_ThenFlags()
    {
        PeerStore store = net.PatientPeers("Alice");
        VerdictApp alice = net.Open("Alice", 1, peerStore: store);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        int changes = 0;
        alice.Changed += () => Interlocked.Increment(ref changes);

        Task<string?> verifying;
        using (net.HoldLock("Alice"))
        {
            verifying = alice.MarkVerifiedAsync(bob.OwnId);

            Assert.False(verifying.IsCompleted);
            AssertStateLockFree(alice);
            Assert.False(verifying.IsCompleted);
            Assert.False(Assert.Single(alice.Peers).Verified);
            Assert.Equal(0, Volatile.Read(ref changes));
        }

        Waits.Until(() => verifying.IsCompleted, "the change ends after the lock is released");
        Assert.Null(await verifying);
        Assert.True(Assert.Single(alice.Peers).Verified);
        Assert.Contains("\"verified\": \"", File.ReadAllText(PeersFile("Alice")), StringComparison.Ordinal);
        Waits.Until(() => Volatile.Read(ref changes) >= 1, "Changed is raised");
    }

    // AC-8
    [Fact]
    public async Task AsyncChanges_LockFree_CompleteOnReturn()
    {
        VerdictApp alice = net.Open("Alice", 1, peerStore: net.PatientPeers("Alice"));
        VerdictApp bob = net.Open("Bob", 2);
        int changes = 0;
        alice.Changed += () => Interlocked.Increment(ref changes);

        Task<string?> adding = alice.AddPeerAsync(bob.OwnCard!);

        Assert.True(adding.IsCompleted);
        Assert.Null(await adding);
        Assert.Equal(1, Volatile.Read(ref changes));

        Task<string?> verifying = alice.MarkVerifiedAsync(bob.OwnId);

        Assert.True(verifying.IsCompleted);
        Assert.Null(await verifying);
        Assert.True(Assert.Single(alice.Peers).Verified);
        Assert.Equal(2, Volatile.Read(ref changes));

        Task<string?> unknown = alice.MarkVerifiedAsync(alice.OwnId);
        Task<string?> bad = alice.AddPeerAsync("not a card");

        Assert.True(unknown.IsCompleted);
        Assert.Equal(VerdictApp.PeerUnknown, await unknown);
        Assert.True(bad.IsCompleted);
        Assert.NotNull(await bad);
        Assert.Equal(2, Volatile.Read(ref changes));
    }

    // AC-6
    [Fact]
    public async Task PeerChanges_LockHeldPastTheWait_FolderInUse_NothingChanged()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2, peerStore: net.ImpatientPeers("Bob"));
        VerdictApp carol = net.Open("Carol", 3);
        VerdictApp dave = net.Open("Dave", 4);
        Assert.Null(bob.AddPeer(carol.OwnCard!));
        Assert.Null(await alice.CreateInviteAsync());
        byte[] before = File.ReadAllBytes(PeersFile("Bob"));
        int changes = 0;
        bob.Changed += () => Interlocked.Increment(ref changes);

        using (net.HoldLock("Bob"))
        {
            Assert.Equal(VerdictApp.FolderInUse, bob.AddPeer(dave.OwnCard!));
            Assert.Equal(VerdictApp.FolderInUse, await bob.AddPeerAsync(dave.OwnCard!));
            Assert.Equal(VerdictApp.FolderInUse, bob.MarkVerified(carol.OwnId));
            Assert.Equal(VerdictApp.FolderInUse, await bob.MarkVerifiedAsync(carol.OwnId));
            Assert.Equal(VerdictApp.FolderInUse, await bob.AcceptInviteAsync(alice.Invite!.Code));
        }

        PeerView only = Assert.Single(bob.Peers);
        Assert.Equal(carol.OwnId, only.Id);
        Assert.False(only.Verified);
        Assert.Equal(before, File.ReadAllBytes(PeersFile("Bob")));
        Assert.Equal(0, bob.Undelivered);
        Assert.Equal(0, Volatile.Read(ref changes));
    }

    // AC-6: a gone or unreadable peers.json is still SaveFailed, for the async calls too.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PeerChangesAsync_FileGoneOrUnreadable_SaveFailed(bool unreadable)
    {
        VerdictApp alice = net.Open("Alice", 1, peerStore: net.ImpatientPeers("Alice"));
        VerdictApp bob = net.Open("Bob", 2);
        VerdictApp carol = net.Open("Carol", 3);
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        string file = PeersFile("Alice");
        File.Delete(file);
        if (unreadable)
        {
            KeyStore.CreateOwnerOnly(file, "not json"u8.ToArray());
        }

        Assert.Equal(VerdictApp.SaveFailed, await alice.AddPeerAsync(carol.OwnCard!));
        Assert.Equal(VerdictApp.SaveFailed, await alice.MarkVerifiedAsync(bob.OwnId));
        Assert.Equal(VerdictApp.SaveFailed, alice.AddPeer(carol.OwnCard!));

        PeerView only = Assert.Single(alice.Peers);
        Assert.Equal(bob.OwnId, only.Id);
        Assert.False(only.Verified);
        Assert.Equal(unreadable, File.Exists(file));
    }

    // AC-9
    [Fact]
    public async Task AcceptInviteAsync_LockHeld_WaitsOffTheStateLock_ThenAddsAndQueuesTheReply()
    {
        VerdictApp alice = net.Open("Alice", 1);
        PeerStore store = net.PatientPeers("Bob");
        VerdictApp bob = net.Open("Bob", 2, peerStore: store);
        Assert.Null(await alice.CreateInviteAsync());
        string code = alice.Invite!.Code;

        Task<string?> accepting;
        using (net.HoldLock("Bob"))
        {
            accepting = bob.AcceptInviteAsync(code);

            Waits.Until(() => store.LockBusyCount >= 2, "the accept waits for the lock");
            Assert.False(accepting.IsCompleted);
            AssertStateLockFree(bob);
            Assert.False(accepting.IsCompleted);
            Assert.Empty(bob.Peers);
            Assert.Equal(0, bob.Undelivered);
        }

        Assert.Null(await accepting);
        PeerView inviter = Assert.Single(bob.Peers);
        Assert.Equal(alice.OwnId, inviter.Id);
        Assert.True(inviter.Verified);
        Assert.Equal(1, bob.Undelivered);

        // The queued invite-reply makes the inviter gain Bob, as without the wait.
        await bob.PollOnceAsync(CancellationToken.None);
        await alice.PollOnceAsync(CancellationToken.None);
        PeerView gained = Assert.Single(alice.Peers);
        Assert.Equal(bob.OwnId, gained.Id);
        Assert.True(gained.Verified);
    }

    // AC-10; job 965: Receive now waits up to VerdictApp.InviteReplyLockWait (outside the state lock) before it
    // returns false.
    [Fact]
    public async Task InviteReply_LockHeld_ReceiveReturnsFalseAfterTheBoundedWait_NextReceiveAddsThePeer()
    {
        PeerStore store = net.PatientPeers("Alice");
        VerdictApp alice = net.Open("Alice", 1, peerStore: store);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(await alice.CreateInviteAsync());
        string code = alice.Invite!.Code;
        Assert.Null(await bob.AcceptInviteAsync(code));
        await bob.PollOnceAsync(CancellationToken.None);
        RelayMessage waiting = Assert.Single(await RelayFor("Alice").FetchAsync(CancellationToken.None));

        using (net.HoldLock("Alice"))
        {
            Task<bool> receiving = Task.Run(() => alice.Receive(waiting));

            Waits.Until(() => receiving.IsCompleted, "Receive returns while the lock is held");
            Assert.False(await receiving);
            Assert.Empty(alice.Peers);
            Assert.Equal(code, alice.Invite!.Code);
        }

        RelayMessage kept = Assert.Single(await RelayFor("Alice").FetchAsync(CancellationToken.None));
        Assert.Equal(waiting.Id, kept.Id);

        Assert.True(alice.Receive(waiting));
        PeerView peer = Assert.Single(alice.Peers);
        Assert.Equal(bob.OwnId, peer.Id);
        Assert.True(peer.Verified);
        Assert.Null(alice.Invite);
    }

    // AC-1, AC-5: Add (card).
    [Fact]
    public void Page_Add_LockHeld_ButtonBusy_StateFree_ThenPeerListed()
    {
        VerdictApp alice = net.Open("Alice", 1, peerStore: net.PatientPeers("Alice"));
        VerdictApp bob = net.Open("Bob", 2);
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);
        cut.Find("textarea.paste").Change(bob.OwnCard!);

        using (net.HoldLock("Alice"))
        {
            cut.Find("button.add").Click();

            AssertBusy(cut.Find("button.add"));
            AssertStateLockFree(alice);
            AssertBusy(cut.Find("button.add"));
            Assert.Empty(cut.FindAll("li.peer"));
        }

        cut.WaitForAssertion(
            () =>
            {
                AssertNotBusy(cut.Find("button.add"));
                Assert.Equal(["Bob"], cut.FindAll("li.peer .name").Select(peer => peer.TextContent));
            },
            Wait.Limit);
        Assert.Empty(cut.FindAll(".error"));
    }

    // AC-1, AC-5: Remove verification.
    [Fact]
    public void Page_Unverify_LockHeld_ButtonBusy_StateFree_ThenUnverified()
    {
        VerdictApp alice = net.Open("Alice", 1, peerStore: net.PatientPeers("Alice"));
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        Assert.Null(alice.MarkVerified(bob.OwnId));
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);

        using (net.HoldLock("Alice"))
        {
            Row(cut, bob.OwnId).QuerySelector("button.unverify")!.Click();

            AssertBusy(Row(cut, bob.OwnId).QuerySelector("button.unverify")!);
            AssertStateLockFree(alice);
            AssertBusy(Row(cut, bob.OwnId).QuerySelector("button.unverify")!);
            Assert.True(Assert.Single(alice.Peers).Verified);
        }

        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("Unverified", Row(cut, bob.OwnId).QuerySelector(".verification")!.TextContent);
                AssertNotBusy(Row(cut, bob.OwnId).QuerySelector("button.verify")!);
            },
            Wait.Limit);
        Assert.Empty(cut.FindAll(".verify-error"));
        Assert.False(Assert.Single(alice.Peers).Verified);
    }

    // AC-1, AC-5: "They match".
    [Fact]
    public void Page_TheyMatch_LockHeld_ButtonBusy_StateFree_ThenVerified()
    {
        VerdictApp alice = net.Open("Alice", 1, peerStore: net.PatientPeers("Alice"));
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);
        Row(cut, bob.OwnId).QuerySelector("button.verify")!.Click();

        using (net.HoldLock("Alice"))
        {
            cut.Find(".compare button.confirm").Click();

            AssertBusy(cut.Find(".compare button.confirm"));
            AssertStateLockFree(alice);
            AssertBusy(cut.Find(".compare button.confirm"));
            Assert.False(Assert.Single(alice.Peers).Verified);
        }

        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("Verified", Row(cut, bob.OwnId).QuerySelector(".verification")!.TextContent);
                AssertNotBusy(Row(cut, bob.OwnId).QuerySelector("button.unverify")!);
            },
            Wait.Limit);
        Assert.Empty(cut.FindAll(".compare"));
        Assert.Empty(cut.FindAll(".verify-error"));
    }

    // AC-1, AC-7: Add (card) times out: the in-use text in the Add alert, in English and German.
    [Fact]
    public void Page_Add_LockHeldPastTheWait_InUseText_EnglishAndGerman()
    {
        VerdictApp alice = net.Open("Alice", 1, peerStore: net.ImpatientPeers("Alice"));
        VerdictApp bob = net.Open("Bob", 2);
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);
        cut.Find("textarea.paste").Change(bob.OwnCard!);

        using (net.HoldLock("Alice"))
        {
            cut.Find("button.add").Click();
        }

        cut.WaitForAssertion(
            () => Assert.Equal(VerdictApp.FolderInUse, cut.Find(".add-peer .error").TextContent), Wait.Limit);
        AssertNotBusy(cut.Find("button.add"));
        Assert.Empty(cut.FindAll("li.peer"));

        Assert.Null(alice.SetLanguage(VerdictSettings.LanguageGerman));

        cut.WaitForAssertion(
            () => Assert.Equal(InUseGerman, cut.Find(".add-peer .error").TextContent), Wait.Limit);
    }

    // AC-7: Remove verification times out: the in-use text in .verify-error, in English and German.
    [Fact]
    public void Page_Unverify_LockHeldPastTheWait_InUseText_EnglishAndGerman()
    {
        VerdictApp alice = net.Open("Alice", 1, peerStore: net.ImpatientPeers("Alice"));
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        Assert.Null(alice.MarkVerified(bob.OwnId));
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);

        using (net.HoldLock("Alice"))
        {
            Row(cut, bob.OwnId).QuerySelector("button.unverify")!.Click();
        }

        cut.WaitForAssertion(
            () => Assert.Equal(VerdictApp.FolderInUse, cut.Find(".verify-error").TextContent), Wait.Limit);
        AssertNotBusy(Row(cut, bob.OwnId).QuerySelector("button.unverify")!);
        Assert.True(Assert.Single(alice.Peers).Verified);

        Assert.Null(alice.SetLanguage(VerdictSettings.LanguageGerman));

        cut.WaitForAssertion(() => Assert.Equal(InUseGerman, cut.Find(".verify-error").TextContent), Wait.Limit);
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

    private static void AssertBusy(IElement button)
    {
        Assert.True(button.HasAttribute("disabled"));
        Assert.Equal("true", button.GetAttribute("aria-busy"));
    }

    private static void AssertNotBusy(IElement button)
    {
        Assert.False(button.HasAttribute("disabled"));
        Assert.False(button.HasAttribute("aria-busy"));
    }

    private static IElement Row(IRenderedComponent<PeersPage> cut, string id)
    {
        return cut.FindAll("li.peer").Single(row => row.GetAttribute("data-id") == id);
    }

    private string PeersFile(string name)
    {
        return Path.Combine(net.FolderOf(name), PeerStore.FileName);
    }

    /// <summary>The participant ids of the peers in <c>peers.json</c> of <paramref name="name"/>.</summary>
    private IEnumerable<string> ParticipantsInFile(string name)
    {
        InstanceKeys keys = KeysOf(name);
        PeerBook book = new PeerStore(net.FolderOf(name)).Load(keys.Identity(name));
        return book.Peers.Select(peer => ParticipantId.FromSigningKey(peer.SigningKey).Value);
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
