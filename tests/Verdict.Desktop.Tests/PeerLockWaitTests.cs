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
/// <see cref="RequestService.FolderInUse"/>. The lock is held by the test (<see cref="Network.HoldLock"/>); a long-wait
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
        Assert.Equal(IdentityLock.InUse, RequestService.FolderInUse);
        Assert.Equal("The data folder is in use by another program.", RequestService.FolderInUse);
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
        Assert.Equal(RequestService.PeerUnknown, await unknown);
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
            Assert.Equal(RequestService.FolderInUse, bob.AddPeer(dave.OwnCard!));
            Assert.Equal(RequestService.FolderInUse, await bob.AddPeerAsync(dave.OwnCard!));
            Assert.Equal(RequestService.FolderInUse, bob.MarkVerified(carol.OwnId));
            Assert.Equal(RequestService.FolderInUse, await bob.MarkVerifiedAsync(carol.OwnId));
            Assert.Equal(RequestService.FolderInUse, await bob.AcceptInviteAsync(alice.Invite!.Code));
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

        Assert.Equal(RequestService.SaveFailed, await alice.AddPeerAsync(carol.OwnCard!));
        Assert.Equal(RequestService.SaveFailed, await alice.MarkVerifiedAsync(bob.OwnId));
        Assert.Equal(RequestService.SaveFailed, alice.AddPeer(carol.OwnCard!));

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

    // AC-10; job 965: Receive now waits up to RequestService.InviteReplyLockWait (outside the state lock) before it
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
            Task<bool> receiving = Task.Run(() => alice.Service.Receive(waiting));

            Waits.Until(() => receiving.IsCompleted, "Receive returns while the lock is held");
            Assert.False(await receiving);
            Assert.Empty(alice.Peers);
            Assert.Equal(code, alice.Invite!.Code);
        }

        RelayMessage kept = Assert.Single(await RelayFor("Alice").FetchAsync(CancellationToken.None));
        Assert.Equal(waiting.Id, kept.Id);

        Assert.True(alice.Service.Receive(waiting));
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
            () => Assert.Equal(RequestService.FolderInUse, cut.Find(".add-peer .error").TextContent), Wait.Limit);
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
            () => Assert.Equal(RequestService.FolderInUse, cut.Find(".verify-error").TextContent), Wait.Limit);
        AssertNotBusy(Row(cut, bob.OwnId).QuerySelector("button.unverify")!);
        Assert.True(Assert.Single(alice.Peers).Verified);

        Assert.Null(alice.SetLanguage(VerdictSettings.LanguageGerman));

        cut.WaitForAssertion(() => Assert.Equal(InUseGerman, cut.Find(".verify-error").TextContent), Wait.Limit);
    }

    // Job 968 AC-1, AC-2, AC-6: while one peer's Verified flag changes (Remove verification or They match), every
    // other peer's Verify, Remove verification and They match is disabled, the clicked one is busy, and the polite
    // status region says "Saving verification…" (EN and DE); afterwards all are enabled and the region is empty.
    [Theory]
    [InlineData("unverify", "en", "Saving verification…")]
    [InlineData("confirm", "en", "Saving verification…")]
    [InlineData("unverify", "de", "Bestätigung wird gespeichert…")]
    [InlineData("confirm", "de", "Bestätigung wird gespeichert…")]
    public void Page_VerificationChange_LockHeld_OtherPeersDisabled_StatusText_ThenEnabled(
        string trigger, string language, string busy)
    {
        VerdictApp alice = net.Open("Alice", 1, peerStore: net.PatientPeers("Alice"));
        if (language == "de")
        {
            Assert.Null(alice.SetLanguage(VerdictSettings.LanguageGerman));
        }

        string bob = AddPeer(alice, "Bob", 70, verified: true);
        string carol = AddPeer(alice, "Carol", 71, verified: true);
        string dave = AddPeer(alice, "Dave", 72, verified: false);
        string eve = AddPeer(alice, "Eve", 73, verified: false);
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);
        AssertStatusIdle(cut);
        Row(cut, dave).QuerySelector("button.verify")!.Click();
        cut.WaitForAssertion(() => Assert.NotNull(Row(cut, dave).QuerySelector(".compare")), Wait.Limit);
        string clicked = trigger == "unverify" ? bob : dave;
        string selector = trigger == "unverify" ? "button.unverify" : ".compare button.confirm";

        using (net.HoldLock("Alice"))
        {
            Row(cut, clicked).QuerySelector(selector)!.Click();

            cut.WaitForAssertion(
                () =>
                {
                    AssertBusy(Row(cut, clicked).QuerySelector(selector)!);
                    Assert.Equal(busy, cut.Find("div.peers-busy").TextContent);
                },
                Wait.Limit);
            IElement status = cut.Find("div.peers-busy");
            Assert.Equal("status", status.GetAttribute("role"));
            Assert.Equal("polite", status.GetAttribute("aria-live"));
            List<IElement> others = OtherPeerButtons(cut, clicked).ToList();
            Assert.Equal(3, others.Count);
            Assert.All(others, button =>
            {
                Assert.True(button.HasAttribute("disabled"));
                Assert.False(button.HasAttribute("aria-busy"));
            });
            if (trigger == "unverify")
            {
                Assert.NotNull(Row(cut, dave).QuerySelector(".compare button.confirm[disabled]"));
            }
        }

        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal(trigger == "confirm", alice.Peers.Single(peer => peer.Id == dave).Verified);
                AssertStatusIdle(cut);
                Assert.All(cut.FindAll("li.peer button"), button => Assert.False(button.HasAttribute("disabled")));
            },
            Wait.Limit);
        Assert.NotEmpty(Row(cut, carol).QuerySelectorAll("button.unverify"));
        Assert.NotEmpty(Row(cut, eve).QuerySelectorAll("button.verify"));
        Assert.Empty(cut.FindAll(".verify-error"));
    }

    // Job 968 AC-2, AC-6: Add says "Adding peer…" in the status region while it waits for the lock (EN and DE); the
    // region is in the DOM and empty before and after.
    [Theory]
    [InlineData("en", "Adding peer…")]
    [InlineData("de", "Kontakt wird hinzugefügt…")]
    public void Page_Add_LockHeld_StatusText_ThenEmpty(string language, string busy)
    {
        VerdictApp alice = net.Open("Alice", 1, peerStore: net.PatientPeers("Alice"));
        if (language == "de")
        {
            Assert.Null(alice.SetLanguage(VerdictSettings.LanguageGerman));
        }

        VerdictApp bob = net.Open("Bob", 2);
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);
        AssertStatusIdle(cut);
        cut.Find("textarea.paste").Change(bob.OwnCard!);

        using (net.HoldLock("Alice"))
        {
            cut.Find("button.add").Click();

            cut.WaitForAssertion(() => Assert.Equal(busy, cut.Find("div.peers-busy").TextContent), Wait.Limit);
            AssertBusy(cut.Find("button.add"));
        }

        cut.WaitForAssertion(
            () =>
            {
                Assert.Single(cut.FindAll("li.peer"));
                AssertStatusIdle(cut);
            },
            Wait.Limit);
    }

    // Job 968 AC-2, AC-6: Create invite code says "Creating invite code…" while the upload is held open (EN and DE),
    // a text of its own, and the region is empty once the code shows.
    [Theory]
    [InlineData("en", "Creating invite code…")]
    [InlineData("de", "Einladungscode wird erstellt…")]
    public void Page_CreateInvite_UploadHeld_StatusText_ThenEmpty(string language, string busy)
    {
        using RelaySwitch relay = new();
        VerdictApp alice = net.Open("Alice", 1, relaySwitch: relay);
        if (language == "de")
        {
            Assert.Null(alice.SetLanguage(VerdictSettings.LanguageGerman));
        }

        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);
        AssertStatusIdle(cut);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        relay.Hold = release.Task;

        cut.Find("button.create-invite").Click();

        cut.WaitForAssertion(() => Assert.Equal(busy, cut.Find("div.peers-busy").TextContent), Wait.Limit);
        AssertBusy(cut.Find("button.create-invite"));
        release.SetResult();
        cut.WaitForAssertion(
            () =>
            {
                Assert.Single(cut.FindAll("textarea.invite-code"));
                AssertStatusIdle(cut);
            },
            Wait.Limit);
    }

    // Job 968 AC-6: the three busy texts differ, in each language.
    [Fact]
    public void BusyTexts_DifferPerAction()
    {
        VerdictApp alice = net.Open("Alice", 1);
        foreach (string language in new[] { VerdictSettings.LanguageEnglish, VerdictSettings.LanguageGerman })
        {
            Assert.Null(alice.SetLanguage(language));
            string[] texts =
            [
                alice.Texts.Get("BusyCreatingInvite"),
                alice.Texts.Get("BusyAddingPeer"),
                alice.Texts.Get("BusySavingVerification"),
            ];
            Assert.Equal(3, texts.Distinct(StringComparer.Ordinal).Count());
            Assert.All(texts, text => Assert.EndsWith("…", text, StringComparison.Ordinal));
        }
    }

    // Job 968 AC-4: docs/desktop.md says the other peers' buttons are disabled (the old "does nothing" sentence is
    // gone) and documents the status region, the form focus and the announcement.
    [Fact]
    public void Docs_DescribeDisabledButtonsStatusFocusAndAnnouncement()
    {
        string docs = string.Join(' ', File.ReadAllText(Path.Combine(LocalisationTests.RepoRoot(), "docs", "desktop.md"))
            .Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries));

        Assert.DoesNotContain("a click on another peer's button meanwhile does nothing", docs, StringComparison.Ordinal);
        Assert.Contains(
            "every other peer's Verify, Remove verification and They match button is disabled meanwhile",
            docs,
            StringComparison.Ordinal);
        Assert.Contains("`div.peers-busy`, `role=\"status\"`, `aria-live=\"polite\"`", docs, StringComparison.Ordinal);
        Assert.Contains("Opening a form moves focus to its first field", docs, StringComparison.Ordinal);
        Assert.Contains("\"Suggestion accepted: <change line>\"", docs, StringComparison.Ordinal);
    }

    /// <summary>The status region is in the DOM, polite, and holds no text.</summary>
    private static void AssertStatusIdle(IRenderedComponent<PeersPage> cut)
    {
        IElement status = cut.Find("div.peers-busy");
        Assert.Equal("polite", status.GetAttribute("aria-live"));
        Assert.Equal("", status.TextContent);
    }

    /// <summary>Every Verify, Remove verification and They match button in the rows of the other peers.</summary>
    private static IEnumerable<IElement> OtherPeerButtons(IRenderedComponent<PeersPage> cut, string clicked)
    {
        return cut.FindAll("li.peer")
            .Where(row => row.GetAttribute("data-id") != clicked)
            .SelectMany(row => row.QuerySelectorAll("button.verify, button.unverify, .compare button.confirm"));
    }

    /// <summary>Adds a peer with made-up keys (no instance of its own) and returns its id.</summary>
    private static string AddPeer(VerdictApp app, string name, byte seed, bool verified)
    {
        PublicIdentity card = new(name, Instances.Bytes(seed), Instances.Bytes((byte)(seed + 40)));
        Assert.Null(app.AddPeer(PeerCard.Format(card)));
        string id = app.Peers.Single(peer => peer.Name == name).Id;
        if (verified)
        {
            Assert.Null(app.MarkVerified(id));
        }

        return id;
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
        PeerBook book = new PeerStore(net.FolderOf(name), convertOlder: true).Load(keys.Identity(name));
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
