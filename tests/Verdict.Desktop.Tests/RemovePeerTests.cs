using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Core.Relay;
using Verdict.Core.Tests.Identity;
using Verdict.Identity;
using Verdict.Tests.Shared;

namespace Verdict.Desktop.Tests;

/// <summary>Job 1164: Alice removes Bob from her peers. Each test has its own instances, relay, fake clock and temp
/// folder; "nothing changed" compares the bytes of the three files and the views.</summary>
public sealed class RemovePeerTests : IDisposable
{
    private const string PeerRemovedText =
        "The person who asked this is no longer one of your peers, so it has ended here. "
        + "Add them again to open it again.";

    private const string DeadlinePassedText =
        "The deadline of this request has passed, so it has ended here and can no longer be answered.";

    private static readonly TimeSpan SyncInterval = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan LongWait = TimeSpan.FromSeconds(60);

    private readonly Network net = new();
    private readonly RelaySwitch aliceSwitch = new();
    private readonly PeerStore alicePeers;
    private readonly VerdictApp bob;
    private readonly VerdictApp carol;
    private VerdictApp alice;

    public RemovePeerTests()
    {
        alicePeers = net.ImpatientPeers("Alice");
        alice = net.Open("Alice", 1, relaySwitch: aliceSwitch, peerStore: alicePeers);
        bob = net.Open("Bob", 2);
        carol = net.Open("Carol", 3);
        Network.Introduce(alice, bob, carol);
    }

    public void Dispose()
    {
        net.Dispose();
    }

    // AC-1, AC-4
    [Fact]
    public void Remove_ThePeerIsGone_AlsoAfterARestartAndInASecondApp()
    {
        VerdictApp second = net.Open("Alice", 11);
        second.Start();
        Waits.Until(() => second.Service.StartChecks == 2, "the start checks of the second app ended");
        Assert.Equal(2, second.Peers.Count);
        int changes = 0;
        alice.Changed += () => Interlocked.Increment(ref changes);

        RemovePeerResult result = alice.RemovePeer(bob.OwnId);

        Assert.Null(result.Refusal);
        Assert.Empty(result.Blocking);
        Assert.Equal(1, Volatile.Read(ref changes));
        Assert.Equal(["Carol"], alice.Peers.Select(peer => peer.Name));
        net.Clock.Advance(SyncInterval);
        Waits.Until(() => second.Peers.Count == 1, "the second app lists one peer");
        Assert.Equal("Carol", Assert.Single(second.Peers).Name);
        alice = net.Reopen(alice, 1, null);
        Assert.Equal(["Carol"], alice.Peers.Select(peer => peer.Name));
    }

    // AC-2, AC-6
    [Theory]
    [InlineData("decider")]
    [InlineData("consulted")]
    [InlineData("escalated")]
    public async Task Remove_InAnOpenRequestOfMine_RefusedAndNothingChanges(string kind)
    {
        ProposeDraft draft = kind == "consulted" ? Draft("Which database?", carol) : Draft("Which database?", bob);
        if (kind == "consulted")
        {
            draft.Rule = DecisionRule.ConsultThenOwner;
            draft.Consulted.Add(bob.OwnId);
        }
        else if (kind == "escalated")
        {
            Due(draft, DeadlineOutcome.Escalate);
        }

        string key = Send(alice, draft);
        if (kind == "escalated")
        {
            net.Clock.Advance(TimeSpan.FromDays(2));
            alice.CheckDeadlines();
            Assert.True(alice.Find(key)!.Escalated);
        }

        string before = State();

        RemovePeerResult result = await alice.RemovePeerAsync(bob.OwnId);

        Assert.Equal(RequestService.PeerInOpenRequests, result.Refusal);
        BlockingRequest blocking = Assert.Single(result.Blocking);
        Assert.Equal((key, "Which database?"), (blocking.Key, blocking.Question));
        Assert.Equal(before, State());
        Assert.Equal(2, alice.Peers.Count);
    }

    // AC-6: once the request is closed the removal succeeds, and the update that closes it, queued before the removal,
    // still reaches Bob.
    [Theory]
    [InlineData(RequestStatus.Withdrawn)]
    [InlineData(RequestStatus.Decided)]
    public async Task Remove_AfterClosingTheRequest_TheClosingUpdateStillArrives(RequestStatus status)
    {
        ProposeDraft draft = Draft("Which database?", bob);
        Due(draft, DeadlineOutcome.Escalate);
        string key = Send(alice, draft);
        await Network.PollAsync(alice, bob);
        aliceSwitch.Down = true;
        if (status == RequestStatus.Withdrawn)
        {
            Assert.Null(alice.Withdraw(key, null));
        }
        else
        {
            net.Clock.Advance(TimeSpan.FromDays(2));
            alice.CheckDeadlines();
            Assert.Null(alice.DecideAsAsker(key, "o1"));
        }

        Assert.Null(alice.RemovePeer(bob.OwnId).Refusal);

        aliceSwitch.Down = false;
        await Network.PollAsync(alice, bob);
        Assert.Equal(status, bob.Find(key)!.Status);
    }

    // AC-6, AC-9: a request whose deadline closes it is closed first; its update is the only new outbox item.
    [Fact]
    public async Task Remove_OnlyADueRequest_ClosesItAndTellsBoth()
    {
        ProposeDraft draft = Draft("Which database?", bob, carol);
        Due(draft, DeadlineOutcome.CloseUndecided);
        string key = Send(alice, draft);
        await Network.PollAsync(alice, bob, carol);
        int outbox = Outbox().Count;
        net.Clock.Advance(TimeSpan.FromDays(2));

        Assert.Null(alice.RemovePeer(bob.OwnId).Refusal);

        Assert.Equal(RequestStatus.Undecided, alice.Find(key)!.Status);
        Assert.Equal(outbox + 2, Outbox().Count);
        Assert.Equal(["Carol"], alice.Peers.Select(peer => peer.Name));
        await Network.PollAsync(alice, bob, carol);
        Assert.Equal(RequestStatus.Undecided, bob.Find(key)!.Status);
        Assert.Equal(RequestStatus.Undecided, carol.Find(key)!.Status);
    }

    // AC-6: next to a blocking request the due one is neither listed nor closed.
    [Fact]
    public void Remove_ADueAndABlockingRequest_ChangesNothing()
    {
        ProposeDraft draft = Draft("Due one?", bob);
        Due(draft, DeadlineOutcome.CloseUndecided);
        string due = Send(alice, draft);
        string blocking = Send(alice, Draft("Open one?", bob));
        net.Clock.Advance(TimeSpan.FromDays(2));
        string before = State();

        RemovePeerResult result = alice.RemovePeer(bob.OwnId);

        Assert.Equal(RequestService.PeerInOpenRequests, result.Refusal);
        Assert.Equal(blocking, Assert.Single(result.Blocking).Key);
        Assert.Equal(before, State());
        Assert.Equal(RequestStatus.Open, alice.Find(due)!.Status);
    }

    // AC-8: an unreadable file refuses the removal before the due request is closed.
    [Theory]
    [InlineData(PeerStore.FileName)]
    [InlineData(RequestStore.FileName)]
    [InlineData("outbox.json")]
    public void Remove_AFileCannotBeRead_NothingWritten(string file)
    {
        ProposeDraft draft = Draft("Due one?", bob);
        Due(draft, DeadlineOutcome.CloseUndecided);
        string key = Send(alice, draft);
        net.Clock.Advance(TimeSpan.FromDays(2));
        File.WriteAllText(PathOf(file), "not json");
        string before = Files();

        RemovePeerResult result = alice.RemovePeer(bob.OwnId);

        Assert.Equal(RequestService.SaveFailed, result.Refusal);
        Assert.Empty(result.Blocking);
        Assert.Equal(before, Files());
        Assert.Equal(2, alice.Peers.Count);
        Assert.Equal(RequestStatus.Open, alice.Find(key)!.Status);
    }

    // AC-8: the one exception: a due request stays closed when peers.json cannot be saved afterwards.
    [Fact]
    public async Task Remove_SavingPeersFails_ThePeerStaysAndADueRequestStaysClosed()
    {
        ProposeDraft draft = Draft("Due one?", bob);
        Due(draft, DeadlineOutcome.CloseUndecided);
        string key = Send(alice, draft);
        await Network.PollAsync(alice, bob);
        net.Clock.Advance(TimeSpan.FromDays(2));
        string peers = Bytes(PeerStore.FileName);
        int outbox = Outbox().Count;
        BlockedWrites.Block(alicePeers);

        Assert.Equal(RequestService.SaveFailed, alice.RemovePeer(bob.OwnId).Refusal);

        Assert.Equal(peers, Bytes(PeerStore.FileName));
        Assert.Equal(2, alice.Peers.Count);
        Assert.Equal(RequestStatus.Undecided, alice.Find(key)!.Status);
        Assert.Equal(outbox + 1, Outbox().Count);
        string before = State();

        Assert.Equal(RequestService.SaveFailed, alice.RemovePeer(bob.OwnId).Refusal);

        Assert.Equal(before, State());
        alicePeers.BeforeWrite = null;
        Assert.Null(alice.RemovePeer(bob.OwnId).Refusal);
        await Network.PollAsync(alice, bob);
        Assert.Equal(RequestStatus.Undecided, bob.Find(key)!.Status);
    }

    // AC-8
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Remove_LockHeldPastTheWait_FolderInUse(bool async)
    {
        string before = State();

        using (net.HoldLock("Alice"))
        {
            RemovePeerResult result = async
                ? await alice.RemovePeerAsync(bob.OwnId)
                : alice.RemovePeer(bob.OwnId);
            Assert.Equal(RequestService.FolderInUse, result.Refusal);
        }

        Assert.Equal(before, State());
    }

    // AC-8
    [Fact]
    public void Remove_UnknownOrOwnId_PeerUnknown()
    {
        string before = State();

        foreach (string id in new[] { alice.OwnId, "", "nobody", net.Open("Dave", 4).OwnId })
        {
            Assert.Equal(RequestService.PeerUnknown, alice.RemovePeer(id).Refusal);
        }

        Assert.Equal(before, State());
        Assert.Null(alice.RemovePeer(bob.OwnId).Refusal);
        before = State();
        Assert.Equal(RequestService.PeerUnknown, alice.RemovePeer(bob.OwnId).Refusal);
        Assert.Equal(before, State());
    }

    // AC-7: one app sends Bob a request while the other one removes him; exactly one of the two succeeds.
    [Fact]
    public async Task SendAndRemoveAtOnce_ExactlyOneSucceeds()
    {
        VerdictApp sender = net.Open(
            "Alice", 12, peerStore: net.PatientPeers("Alice"), inviteReplyLockWait: LongWait);
        VerdictApp remover = net.Open(
            "Alice", 13, peerStore: net.PatientPeers("Alice"), inviteReplyLockWait: LongWait);
        for (int round = 0; round < 10; round++)
        {
            using Barrier together = new(2);
            Task<(string? Key, string? Error)> sending = Task.Run(() =>
            {
                Assert.True(together.SignalAndWait(LongWait));
                return sender.Send(Draft("Which database?", bob));
            });
            Task<RemovePeerResult> removing = Task.Run(() =>
            {
                Assert.True(together.SignalAndWait(LongWait));
                return remover.RemovePeer(bob.OwnId);
            });
            (string? key, string? error) = await sending.WaitAsync(LongWait);
            RemovePeerResult removed = await removing.WaitAsync(LongWait);

            Assert.True(error is null != removed.Refusal is null, $"{error} / {removed.Refusal}");
            sender.Service.SyncFolder();
            remover.Service.SyncFolder();
            foreach (VerdictApp app in new[] { sender, remover, net.Open("Alice", (byte)(20 + round)) })
            {
                Assert.Equal(error is null, app.Peers.Any(peer => peer.Id == bob.OwnId));
                Assert.Equal(error is null ? 1 : 0, app.Sent.Count(sent => sent.Status == RequestStatus.Open));
            }

            Assert.Null(error is null ? sender.Withdraw(key!, null) : remover.AddPeer(bob.OwnCard!));
        }
    }

    // AC-3, AC-4, AC-11: Bob's open request ends here, and comes back with him.
    [Theory]
    [InlineData("card")]
    [InlineData("invite")]
    public async Task Remove_TheirOpenRequestEnds_AddingThemAgainOpensIt(string way)
    {
        string key = Send(bob, Draft("Which editor?", alice));
        await Network.PollAsync(bob, alice);
        Assert.Null(alice.MarkVerified(bob.OwnId));
        string requests = Bytes(RequestStore.FileName);

        Assert.Null(alice.RemovePeer(bob.OwnId).Refusal);

        AssertEnded(key, PeerRemovedText);
        RequestView ended = alice.Find(key)!;
        Assert.Equal(("Bob", true, false), (ended.AskerName, ended.AskerRemoved, ended.AskerVerified));
        Assert.Equal(requests, Bytes(RequestStore.FileName));

        if (way == "card")
        {
            Assert.Null(alice.AddPeer(bob.OwnCard!));
            Assert.False(alice.Peers.Single(peer => peer.Id == bob.OwnId).Verified);
        }
        else
        {
            Assert.Null(await alice.CreateInviteAsync());
            Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));
            await Network.PollAsync(bob, alice);
            Assert.Equal("Bob", alice.InviteAcceptedBy);
        }

        Assert.Empty(alice.Ended);
        RequestView back = Assert.Single(alice.Inbox);
        Assert.Equal((key, false, false), (back.Key, back.AskerRemoved, back.Ended));
        Assert.True(back.CanComment);
        Assert.Null(back.VerdictBlocked);
        Assert.Null(alice.GiveVerdict(key, "o2", null));
        await Network.PollAsync(alice, bob);
        Assert.Equal("o2", bob.Find(key)!.DecidedId);
    }

    // AC-11: a request whose deadline closed it meanwhile stays ended, with the other text before and after.
    [Fact]
    public async Task AddingAgainAfterTheDeadline_TheRequestStaysEnded()
    {
        ProposeDraft draft = Draft("Which editor?", alice);
        Due(draft, DeadlineOutcome.CloseUndecided);
        string key = Send(bob, draft);
        string open = Send(bob, Draft("Which font?", alice));
        await Network.PollAsync(bob, alice);
        Assert.Null(alice.RemovePeer(bob.OwnId).Refusal);
        Assert.Equal(PeerRemovedText, alice.Find(key)!.VerdictBlocked);
        Assert.Equal(2, alice.Ended.Count);

        net.Clock.Advance(TimeSpan.FromDays(2));

        AssertRefused(key, DeadlinePassedText);
        AssertRefused(open, PeerRemovedText);

        Assert.Null(alice.AddPeer(bob.OwnCard!));

        Assert.Equal(open, Assert.Single(alice.Inbox).Key);
        AssertEnded(key, DeadlinePassedText);
        Assert.False(alice.Find(key)!.AskerRemoved);
    }

    // AC-4, AC-9: an answer that was not sent yet still reaches the removed peer.
    [Fact]
    public async Task Remove_UnsentAnswerAndCommentAreStillDelivered()
    {
        string key = Send(bob, Draft("Which editor?", alice));
        await Network.PollAsync(bob, alice);
        aliceSwitch.Down = true;
        Assert.Null(alice.Comment(key, "Looking at it."));
        Assert.Null(alice.GiveVerdict(key, "o2", "Faster."));
        string outbox = Bytes("outbox.json");

        Assert.Null(alice.RemovePeer(bob.OwnId).Refusal);

        Assert.Equal(outbox, Bytes("outbox.json"));
        RequestView ended = alice.Find(key)!;
        Assert.Equal(("o2", false), (ended.OwnVerdictId, ended.CanResend));
        Assert.Equal(PeerRemovedText, alice.ResendVerdict(key));
        aliceSwitch.Down = false;
        await Network.PollAsync(alice, bob);
        Assert.Equal("o2", bob.Find(key)!.DecidedId);
        Assert.Equal("Looking at it.", Assert.Single(bob.Find(key)!.Comments).Text);
    }

    // AC-4: every name of an old request stays, with the flag.
    [Fact]
    public async Task OldRequests_ShowTheNameMarkedRemoved()
    {
        string key = Send(alice, Draft("Which database?", bob));
        await Network.PollAsync(alice, bob);
        Assert.Null(bob.Comment(key, "Fine."));
        Assert.Null(bob.GiveVerdict(key, "o1", "Small."));
        await Network.PollAsync(bob, alice);

        Assert.Null(alice.RemovePeer(bob.OwnId).Refusal);

        foreach (VerdictApp app in new[] { alice, net.Open("Alice", 11) })
        {
            RequestView view = app.Find(key)!;
            ParticipantView person = Assert.Single(view.Participants);
            Assert.Equal(("Bob", true), (person.Name, person.Removed));
            CommentView comment = Assert.Single(view.Comments);
            Assert.Equal(("Bob", true), (comment.AuthorName, comment.AuthorRemoved));
            DecidedByView decided = Assert.Single(view.DecidedBy);
            Assert.Equal(("Bob", true), (decided.Name, decided.Removed));
        }

        Assert.Null(alice.AddPeer(bob.OwnCard!));
        Assert.False(Assert.Single(alice.Find(key)!.Participants).Removed);
        Assert.False(Assert.Single(alice.Find(key)!.Comments).AuthorRemoved);
        Assert.False(Assert.Single(alice.Find(key)!.DecidedBy).Removed);
    }

    // AC-10
    [Fact]
    public async Task ALaterMessageOfTheRemovedPeer_IsRefusedAndDeleted()
    {
        string key = Send(bob, Draft("Which editor?", alice));
        await Network.PollAsync(bob, alice);
        Assert.Null(alice.RemovePeer(bob.OwnId).Refusal);
        string requests = Bytes(RequestStore.FileName);
        int refused = alice.RefusedCount;
        Assert.Null(bob.Withdraw(key, "Never mind."));

        await Network.PollAsync(bob, alice);

        Assert.Equal(refused + 1, alice.RefusedCount);
        Assert.Equal(requests, Bytes(RequestStore.FileName));
        InstanceKeys keys = new KeyStore(Instances.Curve, new FixedRandomSource(99))
            .LoadOrCreate(net.FolderOf("Alice"));
        Assert.Empty(await net.ClientFor(keys).FetchAsync(CancellationToken.None));
    }

    // AC-12
    [Fact]
    public async Task EndedRequestsDoNotUseUpTheTotalCap()
    {
        alice = net.Reopen(alice, 1, new InboundCaps { OpenTotal = 2 });
        Send(bob, Draft("One?", alice));
        Send(bob, Draft("Two?", alice));
        await Network.PollAsync(bob, alice);
        Assert.Equal(2, alice.Inbox.Count);
        Assert.Null(alice.RemovePeer(bob.OwnId).Refusal);

        string key = Send(carol, Draft("Three?", alice));
        await Network.PollAsync(carol, alice);

        Assert.Equal(key, Assert.Single(alice.Inbox).Key);
        Assert.Equal(2, alice.Ended.Count);
        Assert.Equal(0, alice.RefusedCount);
    }

    // AC-13
    [Fact]
    public async Task ARequestOfSomeoneElse_TheRemovedPersonOnlyTakesPart_StaysAnswerable()
    {
        ProposeDraft draft = Draft("Which city?", alice, bob);
        draft.Rule = DecisionRule.AllAgree;
        string key = Send(carol, draft);
        await Network.PollAsync(carol, alice, bob);

        Assert.Null(alice.RemovePeer(bob.OwnId).Refusal);

        RequestView view = Assert.Single(alice.Inbox);
        Assert.Empty(alice.Ended);
        ParticipantView person = view.Participants.Single(one => one.Id == bob.OwnId);
        Assert.Equal(("Bob", true), (person.Name, person.Removed));
        Assert.Null(carol.Comment(key, "Any news?"));
        await Network.PollAsync(carol, alice);
        Assert.Equal("Any news?", Assert.Single(alice.Find(key)!.Comments).Text);
        Assert.Null(alice.Comment(key, "Soon."));
        Assert.Null(alice.GiveVerdict(key, "o1", null));
        Assert.Null(bob.GiveVerdict(key, "o1", null));
        await Network.PollAsync(alice, bob, carol, alice);
        Assert.Equal(RequestStatus.Decided, carol.Find(key)!.Status);
        Assert.Equal(RequestStatus.Decided, alice.Find(key)!.Status);
    }

    // AC-14
    [Fact]
    public async Task ReopenWithARemovedParticipant_RefusedUntilAddedAgain()
    {
        string key = Send(alice, Draft("Which database?", bob));
        await Network.PollAsync(alice, bob);
        Assert.Null(bob.GiveVerdict(key, "o1", null));
        await Network.PollAsync(bob, alice);
        Assert.Null(alice.RemovePeer(bob.OwnId).Refusal);
        string before = State();

        Assert.Equal(
            "A participant of this request is no longer one of your peers. Add the person again, then reopen it.",
            alice.Reopen(key, null));

        Assert.Equal(before, State());
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        Assert.Null(alice.Reopen(key, null));
        await Network.PollAsync(alice, bob);
        Assert.Equal((RequestStatus.Open, 2), (bob.Find(key)!.Status, bob.Find(key)!.Round));
    }

    // The note on an accepted invite goes with the peer it names.
    [Fact]
    public async Task Remove_ClearsTheInviteAcceptedNote()
    {
        VerdictApp dave = net.Open("Dave", 4);
        Assert.Null(await alice.CreateInviteAsync());
        Assert.Null(await dave.AcceptInviteAsync(alice.Invite!.Code));
        await Network.PollAsync(dave, alice);
        Assert.Equal("Dave", alice.InviteAcceptedBy);
        Assert.Null(alice.RemovePeer(bob.OwnId).Refusal);
        Assert.Equal("Dave", alice.InviteAcceptedBy);

        Assert.Null(alice.RemovePeer(dave.OwnId).Refusal);

        Assert.Null(alice.InviteAcceptedBy);
    }

    private static ProposeDraft Draft(string question, params VerdictApp[] deciders)
    {
        ProposeDraft draft = new()
        {
            Question = question,
            Rule = deciders.Length == 1 ? DecisionRule.SingleOwner : DecisionRule.AllAgree,
        };
        draft.Options[0].Title = "SQLite";
        draft.Options[1].Title = "Postgres";
        draft.Deciders.AddRange(deciders.Select(decider => decider.OwnId));
        return draft;
    }

    private static string Send(VerdictApp from, ProposeDraft draft)
    {
        (string? key, string? error) = from.Send(draft);
        Assert.Null(error);
        return key!;
    }

    /// <summary>The request is due in a day, with <paramref name="outcome"/>.</summary>
    private void Due(ProposeDraft draft, DeadlineOutcome outcome)
    {
        draft.Deadline = net.Clock.GetUtcNow().AddDays(1);
        draft.Outcome = outcome;
    }

    /// <summary>The request left the inbox, is in <c>Ended</c> and readable, and cannot be answered.</summary>
    private void AssertEnded(string key, string text)
    {
        Assert.DoesNotContain(alice.Inbox, view => view.Key == key);
        Assert.Equal(key, Assert.Single(alice.Ended).Key);
        RequestView ended = alice.Find(key)!;
        Assert.Equal((true, RequestStatus.Open, text), (ended.Ended, ended.Status, ended.VerdictBlocked));
        Assert.False(ended.CanComment || ended.CanSuggest || ended.CanResend || ended.ReminderDue);
        AssertRefused(key, text);
    }

    private void AssertRefused(string key, string text)
    {
        string before = State();
        Assert.Equal(text, alice.Find(key)!.VerdictBlocked);
        Assert.Equal(text, alice.GiveVerdict(key, "o1", null));
        Assert.Equal(text, alice.ResendVerdict(key));
        Assert.Equal(text, alice.Comment(key, "Hello?"));
        Assert.Equal(text, alice.Suggest(
            key, new SuggestionDraft { Change = SuggestionChange.AddPro, OptionId = "o1", Text = "fast" }));
        Assert.Equal(before, State());
    }

    private List<OutboxItem> Outbox()
    {
        return new FileOutboxStore(net.FolderOf("Alice")).Items.ToList();
    }

    private string PathOf(string file)
    {
        return Path.Combine(net.FolderOf("Alice"), file);
    }

    private string Bytes(string file)
    {
        string path = PathOf(file);
        return File.Exists(path) ? Convert.ToHexString(File.ReadAllBytes(path)) : "";
    }

    private string Files()
    {
        return string.Join("\n", Bytes(PeerStore.FileName), Bytes(RequestStore.FileName), Bytes("outbox.json"));
    }

    /// <summary>The bytes of the three files and what the app shows.</summary>
    private string State()
    {
        return Files() + "\n" + System.Text.Json.JsonSerializer.Serialize(
            new { alice.Peers, alice.Inbox, alice.Ended, alice.Sent });
    }
}
