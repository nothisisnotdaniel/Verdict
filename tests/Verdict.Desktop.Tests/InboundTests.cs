using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Core.Messages;
using Verdict.Core.Relay;
using Verdict.Core.Tests.Identity;
using Verdict.Core.Tests.Relay;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>AC-7: forged, replayed and wrong-sender blobs posted straight to the relay are dropped (deleted from the
/// relay), change nothing, are never answered, and raise the refused count with a fixed reason.</summary>
public sealed class InboundTests : IDisposable
{
    private readonly Trio trio = new();
    private readonly InstanceKeys aliceKeys;
    private readonly InstanceKeys bobKeys;
    private readonly InstanceKeys carolKeys;

    public InboundTests()
    {
        aliceKeys = Keys("Alice");
        bobKeys = Keys("Bob");
        carolKeys = Keys("Carol");
    }

    public void Dispose()
    {
        trio.Dispose();
    }

    [Fact]
    public async Task Garbage_Dropped()
    {
        await PostAsync(aliceKeys, bobKeys, [1, 2, 3]);

        await ExpectDroppedAsync(trio.B, bobKeys, null);
    }

    [Fact]
    public async Task UnknownSender_Dropped()
    {
        InstanceKeys stranger = Instances.Keys(77);
        string key = await trio.AskAsync();
        DecisionRequest request = Stored(trio.Net.FolderOf("Alice"));
        byte[] blob = Instances.Envelope.Seal(
            stranger, bobKeys.Identity("Bob"), CommentMessages.Kind,
            CommentMessages.Payload(request.Id, "c1", "hi"), new FixedRandomSource(40));
        await PostAsync(stranger, bobKeys, blob);

        await ExpectDroppedAsync(trio.B, bobKeys, null, key);
    }

    [Fact]
    public async Task Request_NotNamingInstance_Dropped()
    {
        DecisionRequest request = new("req-c", ParticipantId.FromSigningKey(carolKeys.SigningKey), trio.Net.Clock);
        request.SetQuestion("Q?");
        request.SetOptions([new DecisionOption("o1", "One", [], []), new DecisionOption("o2", "Two", [], [])]);
        request.SetDeciders([ParticipantId.FromSigningKey(aliceKeys.SigningKey)]);
        request.Open(trio.Net.Clock.GetUtcNow());
        await SealAndPostAsync(carolKeys, bobKeys, RequestMessages.Kind, RequestMessages.Payload(request));

        await ExpectDroppedAsync(trio.B, bobKeys, "The request does not name this instance.");
    }

    [Fact]
    public async Task Request_Replayed_Dropped()
    {
        string key = await trio.AskAsync();
        DecisionRequest request = Stored(trio.Net.FolderOf("Alice"));
        await SealAndPostAsync(aliceKeys, bobKeys, RequestMessages.Kind, RequestMessages.Payload(request));

        await ExpectDroppedAsync(trio.B, bobKeys, "The request is already known.", key);
    }

    [Fact]
    public async Task Update_FromNonAsker_Dropped()
    {
        string key = await trio.AskAsync();
        DecisionRequest request = Stored(trio.Net.FolderOf("Alice"));
        await SealAndPostAsync(carolKeys, bobKeys, UpdateMessages.Kind, UpdateMessages.Payload(request, 5));

        await ExpectDroppedAsync(trio.B, bobKeys, "The update is for an unknown request.", key);
    }

    [Fact]
    public async Task Update_NotNewer_Dropped()
    {
        string key = await trio.AskAsync();
        Assert.Null(trio.C.Comment(key, "Fine."));
        await Network.PollAsync(trio.C, trio.A, trio.B);
        Assert.Equal(1, trio.B.Find(key)!.Revision);
        DecisionRequest request = Stored(trio.Net.FolderOf("Alice"));
        request.AddComment(ParticipantId.FromSigningKey(aliceKeys.SigningKey), "Forged later text.");
        await SealAndPostAsync(aliceKeys, bobKeys, UpdateMessages.Kind, UpdateMessages.Payload(request, 1));

        await ExpectDroppedAsync(trio.B, bobKeys, "The update is not newer than the one held.", key);
        Assert.Single(trio.B.Find(key)!.Comments);
    }

    [Fact]
    public async Task Comment_ForRequestNotAsked_Dropped()
    {
        string key = await trio.AskAsync();
        DecisionRequest request = Stored(trio.Net.FolderOf("Alice"));
        await SealAndPostAsync(
            carolKeys, bobKeys, CommentMessages.Kind, CommentMessages.Payload(request.Id, "c9", "Sneaky."));

        await ExpectDroppedAsync(
            trio.B, bobKeys, "The comment is for a request this instance did not propose.", key);
    }

    [Fact]
    public async Task Comment_Replayed_Dropped()
    {
        string key = await trio.AskAsync();
        Assert.Null(trio.C.Comment(key, "Fine."));
        await Network.PollAsync(trio.C, trio.A);
        StoredRequest stored = Assert.Single(new RequestStore(trio.Net.FolderOf("Alice")).Load());
        CommentKey taken = Assert.Single(stored.CommentIds);
        await SealAndPostAsync(
            carolKeys, aliceKeys, CommentMessages.Kind,
            CommentMessages.Payload(stored.Record.Id, taken.CommentId, "Fine."));

        await ExpectDroppedAsync(trio.A, aliceKeys, "The comment was already taken.", key);
        Assert.Single(trio.A.Find(key)!.Comments);
    }

    [Fact]
    public async Task Comment_FromNonParticipant_Dropped()
    {
        string key = await trio.AskAsync();
        VerdictApp dave = trio.Net.Open("Dave", 4);
        Network.Introduce(trio.A, dave);
        InstanceKeys daveKeys = Keys("Dave");
        DecisionRequest request = Stored(trio.Net.FolderOf("Alice"));
        await SealAndPostAsync(
            daveKeys, aliceKeys, CommentMessages.Kind, CommentMessages.Payload(request.Id, "d1", "Me too."));

        await ExpectDroppedAsync(trio.A, aliceKeys, null, key);
    }

    [Fact]
    public async Task Verdict_FromConsulted_Dropped()
    {
        string key = await trio.AskAsync();
        DecisionRequest request = Stored(trio.Net.FolderOf("Alice"));
        await SealAndPostAsync(
            carolKeys, aliceKeys, SignedVerdicts.Kind, SignedVerdicts.Payload(request.Id, 1, "o1", null));

        await ExpectDroppedAsync(trio.A, aliceKeys, null, key);
        Assert.Equal(RequestStatus.Open, trio.A.Find(key)!.Status);
    }

    [Fact]
    public async Task Verdict_ForRequestNotAsked_Dropped()
    {
        string key = await trio.AskAsync();
        DecisionRequest request = Stored(trio.Net.FolderOf("Alice"));
        await SealAndPostAsync(
            aliceKeys, bobKeys, SignedVerdicts.Kind, SignedVerdicts.Payload(request.Id, 1, "o1", null));

        await ExpectDroppedAsync(trio.B, bobKeys, "The verdict is for a request this instance did not propose.", key);
    }

    // Review round 1: a verdict has no id or counter, so once a decider's verdict is taken every later verdict
    // from that decider is dropped, and the asker keeps the first. Job 729 AC-1, AC-2, AC-4: an identical repeat
    // (same option, another reason) is dropped quietly, without counting; another option is counted as refused.
    // Job 866 AC-1, AC-3, AC-7: each quiet repeat counts in RepeatedVerdictCount (Bob is the last repeating peer);
    // the changed option is refused and leaves that count as it was.
    [Fact]
    public async Task Verdict_ReplayedOrChanged_Dropped()
    {
        ProposeDraft draft = trio.Draft();
        draft.Rule = DecisionRule.AllAgree;
        draft.Consulted.Clear();
        draft.Deciders.Add(trio.C.OwnId);
        (string? key, string? error) = trio.A.Send(draft);
        Assert.Null(error);
        await Network.PollAsync(trio.A, trio.B, trio.C);
        Assert.Null(trio.B.GiveVerdict(key!, "o1", "First."));
        await Network.PollAsync(trio.B, trio.A, trio.B, trio.C);
        Assert.Equal(RequestStatus.Open, trio.A.Find(key!)!.Status);
        Assert.Equal("SQLite", Bob(key!).Answer);
        string id = trio.A.Find(key!)!.Id;

        await SealAndPostAsync(
            bobKeys, aliceKeys, SignedVerdicts.Kind, SignedVerdicts.Payload(id, 1, "o1", "Other reason."));
        await ExpectQuietDropAsync(trio.A, aliceKeys, key!);
        await SealAndPostAsync(bobKeys, aliceKeys, SignedVerdicts.Kind, SignedVerdicts.Payload(id, 1, "o1", "First."));
        await ExpectQuietDropAsync(trio.A, aliceKeys, key!);
        Assert.Equal(0, trio.A.RefusedCount);
        Assert.Null(trio.A.LastRefusal);
        Assert.Equal(2, trio.A.RepeatedVerdictCount);
        Assert.Equal("Bob", trio.A.LastRepeatPeer);
        Assert.Equal("First.", BobsStoredReason());

        await SealAndPostAsync(bobKeys, aliceKeys, SignedVerdicts.Kind, SignedVerdicts.Payload(id, 1, "o2", null));
        await ExpectDroppedAsync(trio.A, aliceKeys, RequestService.VerdictKnown, key);
        Assert.Equal(1, trio.A.RefusedCount);
        Assert.Equal(2, trio.A.RepeatedVerdictCount);
        Assert.Equal("Bob", trio.A.LastRepeatPeer);

        Assert.Equal("SQLite", Bob(key!).Answer);
        Assert.Equal("First.", BobsStoredReason());
        Assert.Equal(RequestStatus.Open, trio.A.Find(key!)!.Status);
    }

    // Job 729 AC-6: once the request is decided, an identical repeat of Bob's held verdict is still dropped quietly;
    // a verdict payload from Bob that does not parse is refused with the reader's text and counted.
    // Job 866 AC-1, AC-7: two repeats from Bob then one from Carol count 3 with Carol last; the malformed payload
    // leaves the repeat count and the last repeating peer as they were.
    [Fact]
    public async Task Verdict_RepeatAfterDecided_QuietMalformedCounted()
    {
        ProposeDraft draft = trio.Draft();
        draft.Rule = DecisionRule.AllAgree;
        draft.Consulted.Clear();
        draft.Deciders.Add(trio.C.OwnId);
        (string? key, string? error) = trio.A.Send(draft);
        Assert.Null(error);
        await Network.PollAsync(trio.A, trio.B, trio.C);
        Assert.Null(trio.B.GiveVerdict(key!, "o1", null));
        Assert.Null(trio.C.GiveVerdict(key!, "o1", null));
        await Network.PollAsync(trio.B, trio.C, trio.A);
        Assert.Equal(RequestStatus.Decided, trio.A.Find(key!)!.Status);
        Assert.Equal(0, trio.A.RefusedCount);
        string id = trio.A.Find(key!)!.Id;

        Assert.Equal(0, trio.A.RepeatedVerdictCount);
        Assert.Null(trio.A.LastRepeatPeer);
        await SealAndPostAsync(bobKeys, aliceKeys, SignedVerdicts.Kind, SignedVerdicts.Payload(id, 1, "o1", null));
        await ExpectQuietDropAsync(trio.A, aliceKeys, key!);
        Assert.Equal(0, trio.A.RefusedCount);
        Assert.Equal(1, trio.A.RepeatedVerdictCount);
        await SealAndPostAsync(bobKeys, aliceKeys, SignedVerdicts.Kind, SignedVerdicts.Payload(id, 1, "o1", "Again."));
        await ExpectQuietDropAsync(trio.A, aliceKeys, key!);
        await SealAndPostAsync(carolKeys, aliceKeys, SignedVerdicts.Kind, SignedVerdicts.Payload(id, 1, "o1", null));
        await ExpectQuietDropAsync(trio.A, aliceKeys, key!, "Carol");
        Assert.Equal(3, trio.A.RepeatedVerdictCount);
        Assert.Equal("Carol", trio.A.LastRepeatPeer);
        Assert.Equal(0, trio.A.RefusedCount);

        await SealAndPostAsync(bobKeys, aliceKeys, SignedVerdicts.Kind, "not json"u8.ToArray());
        await ExpectDroppedAsync(trio.A, aliceKeys, "The verdict payload is not valid.", key);
        Assert.Equal(1, trio.A.RefusedCount);
        Assert.Equal(3, trio.A.RepeatedVerdictCount);
        Assert.Equal("Carol", trio.A.LastRepeatPeer);
        Assert.Equal(RequestStatus.Decided, trio.A.Find(key!)!.Status);
    }

    // Job 709 AC-12: after the asker reopens a request, a verdict for the earlier round (a late or replayed one) is
    // dropped and counted as refused; the new round stays open.
    [Fact]
    public async Task Verdict_ForEarlierRound_Dropped()
    {
        ProposeDraft draft = trio.Draft();
        draft.Rule = DecisionRule.SingleOwner;
        (string? key, string? error) = trio.A.Send(draft);
        Assert.Null(error);
        await Network.PollAsync(trio.A, trio.B, trio.C);
        Assert.Null(trio.B.GiveVerdict(key!, "o1", null));
        await Network.PollAsync(trio.B, trio.A);
        Assert.Equal(RequestStatus.Decided, trio.A.Find(key!)!.Status);
        Assert.Null(trio.A.Reopen(key!, null));
        await Network.PollAsync(trio.A);
        string id = trio.A.Find(key!)!.Id;

        await SealAndPostAsync(bobKeys, aliceKeys, SignedVerdicts.Kind, SignedVerdicts.Payload(id, 1, "o2", null));
        await ExpectDroppedAsync(trio.A, aliceKeys, SignedVerdicts.OtherRound, key);

        Assert.Equal(RequestStatus.Open, trio.A.Find(key!)!.Status);
        Assert.Equal(2, trio.A.Find(key!)!.Round);
        Assert.Equal(0, trio.A.RepeatedVerdictCount);
        Assert.Null(trio.A.LastRepeatPeer);
    }

    // Job 866 AC-6: the repeated-verdicts count lives in memory only: 0 and no last peer on a fresh app, and again
    // after the app is closed and opened on the same data folder.
    [Fact]
    public async Task RepeatedVerdicts_InMemoryOnly_ZeroAfterReopen()
    {
        Assert.Equal(0, trio.A.RepeatedVerdictCount);
        Assert.Null(trio.A.LastRepeatPeer);
        ProposeDraft draft = trio.Draft();
        draft.Rule = DecisionRule.SingleOwner;
        (string? key, string? error) = trio.A.Send(draft);
        Assert.Null(error);
        await Network.PollAsync(trio.A, trio.B, trio.C);
        Assert.Null(trio.B.GiveVerdict(key!, "o1", null));
        await Network.PollAsync(trio.B, trio.A);
        string id = trio.A.Find(key!)!.Id;
        await SealAndPostAsync(bobKeys, aliceKeys, SignedVerdicts.Kind, SignedVerdicts.Payload(id, 1, "o1", null));
        await ExpectQuietDropAsync(trio.A, aliceKeys, key!);
        Assert.Equal(1, trio.A.RepeatedVerdictCount);

        VerdictApp reopened = trio.Net.Reopen(trio.A, 1, null);

        Assert.Equal(0, reopened.RepeatedVerdictCount);
        Assert.Null(reopened.LastRepeatPeer);
        Assert.Equal(0, reopened.RefusedCount);
        Assert.Equal(RequestStatus.Decided, reopened.Find(key!)!.Status);
    }

    [Fact]
    public async Task UnknownKind_Dropped()
    {
        await SealAndPostAsync(aliceKeys, bobKeys, "gossip", [1]);

        await ExpectDroppedAsync(trio.B, bobKeys, "The message kind is not known.");
    }

    // Job 745 AC-14 (a): a peer another program on the data folder (Context) added to peers.json is known to the
    // running instance at the next message, without a restart.
    [Fact]
    public async Task PeerAddedByAnotherProgram_AcceptedWithoutRestart()
    {
        VerdictApp dave = trio.Net.Open("Dave", 4);
        InstanceKeys daveKeys = Keys("Dave");
        Assert.Null(dave.AddPeer(trio.B.OwnCard!));
        Assert.Null(dave.Send(DraftFor(trio.B, "Before?")).Error);
        await dave.PollOnceAsync(CancellationToken.None);
        await ExpectDroppedAsync(trio.B, bobKeys, null);
        Assert.Empty(trio.B.Inbox);

        new PeerStore(trio.Net.FolderOf("Bob")).Change(
            bobKeys.Identity("Bob"), book => book.Add(daveKeys.Identity("Dave")));
        Assert.Null(dave.Send(DraftFor(trio.B, "After?")).Error);
        await Network.PollAsync(dave, trio.B);

        Assert.Equal("After?", Assert.Single(trio.B.Inbox).Question);
        Assert.Equal(1, trio.B.RefusedCount);
        Assert.Contains(trio.B.Peers, peer => peer.Id == dave.OwnId);
        Assert.Empty(await trio.Net.ClientFor(bobKeys).FetchAsync(CancellationToken.None));
    }

    // Job 745 AC-14 (c): a peer another program removed from peers.json is refused from then on.
    [Fact]
    public async Task PeerRemovedByAnotherProgram_RefusedAfterwards()
    {
        PublicIdentity own = bobKeys.Identity("Bob");
        PeerBook withoutAlice = new(own);
        withoutAlice.Add(carolKeys.Identity("Carol"));
        new PeerStore(trio.Net.FolderOf("Bob")).Save(withoutAlice);

        Assert.Null(trio.A.Send(trio.Draft()).Error);
        await trio.A.PollOnceAsync(CancellationToken.None);

        await ExpectDroppedAsync(trio.B, bobKeys, null);
        Assert.Empty(trio.B.Inbox);
        Assert.Equal([trio.C.OwnId], trio.B.Peers.Select(peer => peer.Id));
    }

    // Job 745 AC-15: a peers.json that cannot be read never falls back to the old book: Receive returns false,
    // nothing changes and the message stays on the relay until the file is valid again.
    [Fact]
    public async Task PeerFileUnreadable_KeptOnRelay()
    {
        string file = Path.Combine(trio.Net.FolderOf("Bob"), PeerStore.FileName);
        byte[] valid = File.ReadAllBytes(file);
        Assert.Null(trio.A.Send(trio.Draft()).Error);
        await trio.A.PollOnceAsync(CancellationToken.None);
        File.WriteAllText(file, "{\"version\":2,\"peers\":[42]}");
        string[] peersBefore = trio.B.Peers.Select(peer => peer.Id).ToArray();

        await trio.B.PollOnceAsync(CancellationToken.None);
        RelayMessage waiting = Assert.Single(await trio.Net.ClientFor(bobKeys).FetchAsync(CancellationToken.None));
        bool taken = trio.B.Service.Receive(waiting);

        Assert.False(taken);
        Assert.Empty(trio.B.Inbox);
        Assert.Equal(0, trio.B.RefusedCount);
        Assert.Null(trio.B.LastRefusal);
        Assert.Equal(peersBefore, trio.B.Peers.Select(peer => peer.Id));
        Assert.False(File.Exists(Path.Combine(trio.Net.FolderOf("Bob"), RequestStore.FileName)));
        Assert.Single(await trio.Net.ClientFor(bobKeys).FetchAsync(CancellationToken.None));

        File.WriteAllBytes(file, valid);
        await trio.B.PollOnceAsync(CancellationToken.None);

        Assert.Single(trio.B.Inbox);
        Assert.Equal(0, trio.B.RefusedCount);
        Assert.Empty(await trio.Net.ClientFor(bobKeys).FetchAsync(CancellationToken.None));
    }

    // Job 746 AC-5: a peers.json deleted while the app runs is not an empty book: Receive returns false for a
    // message from a known peer, nothing changes and the blob stays on the relay; with the file back (its old
    // bytes) the same message is taken.
    [Fact]
    public async Task PeerFileGone_KeptOnRelay()
    {
        string folder = trio.Net.FolderOf("Bob");
        string file = Path.Combine(folder, PeerStore.FileName);
        byte[] valid = File.ReadAllBytes(file);
        Assert.Null(trio.A.Send(trio.Draft()).Error);
        await trio.A.PollOnceAsync(CancellationToken.None);
        string[] peersBefore = trio.B.Peers.Select(peer => peer.Id).ToArray();
        Assert.NotEmpty(peersBefore);
        File.Delete(file);

        RelayMessage waiting = Assert.Single(await trio.Net.ClientFor(bobKeys).FetchAsync(CancellationToken.None));
        bool taken = trio.B.Service.Receive(waiting);
        await trio.B.PollOnceAsync(CancellationToken.None);

        Assert.False(taken);
        Assert.Empty(trio.B.Inbox);
        Assert.Equal(0, trio.B.RefusedCount);
        Assert.Null(trio.B.LastRefusal);
        Assert.Equal(peersBefore, trio.B.Peers.Select(peer => peer.Id));
        Assert.False(File.Exists(Path.Combine(folder, RequestStore.FileName)));
        Assert.False(File.Exists(file));
        Assert.Single(await trio.Net.ClientFor(bobKeys).FetchAsync(CancellationToken.None));

        KeyStore.CreateOwnerOnly(file, valid);
        bool takenThen = trio.B.Service.Receive(waiting);

        Assert.True(takenThen);
        Assert.Single(trio.B.Inbox);
        Assert.Equal(0, trio.B.RefusedCount);
        Assert.Equal(peersBefore, trio.B.Peers.Select(peer => peer.Id));
    }

    private static ProposeDraft DraftFor(VerdictApp decider, string question)
    {
        ProposeDraft draft = new() { Question = question, Rule = DecisionRule.SingleOwner };
        draft.Options[0].Title = "SQLite";
        draft.Options[1].Title = "Postgres";
        draft.Deciders.Add(decider.OwnId);
        return draft;
    }

    private ParticipantView Bob(string key)
    {
        return trio.A.Find(key)!.Participants.Single(person => person.Id == trio.B.OwnId);
    }

    private string? BobsStoredReason()
    {
        return Stored(trio.Net.FolderOf("Alice")).Verdicts.Single(verdict => verdict.Decider.Value == trio.B.OwnId).Reason;
    }

    /// <summary>One poll of <paramref name="app"/>: the blob is deleted from the relay, the refused count and last
    /// reason, the request file bytes and revision are unchanged, and nothing is sent; the repeated-verdicts count
    /// rises by 1 and <paramref name="sender"/> is the last repeating peer (job 866 AC-1, AC-6).</summary>
    private async Task ExpectQuietDropAsync(VerdictApp app, InstanceKeys keys, string key, string sender = "Bob")
    {
        string folder = trio.Net.FolderOf(app.OwnName);
        string requestsFile = Path.Combine(folder, RequestStore.FileName);
        byte[] before = File.ReadAllBytes(requestsFile);
        int sentBefore = new FileOutboxStore(folder).Items.Count;
        int refusedBefore = app.RefusedCount;
        string? lastBefore = app.LastRefusal;
        long revisionBefore = app.Find(key)!.Revision;
        RequestStatus statusBefore = app.Find(key)!.Status;
        int repeatsBefore = app.RepeatedVerdictCount;

        await app.PollOnceAsync(CancellationToken.None);

        Assert.Equal(repeatsBefore + 1, app.RepeatedVerdictCount);
        Assert.Equal(sender, app.LastRepeatPeer);
        Assert.Equal(refusedBefore, app.RefusedCount);
        Assert.Equal(lastBefore, app.LastRefusal);
        Assert.Equal(before, File.ReadAllBytes(requestsFile));
        Assert.Equal(sentBefore, new FileOutboxStore(folder).Items.Count);
        Assert.Equal(0, app.Undelivered);
        Assert.Equal(revisionBefore, app.Find(key)!.Revision);
        Assert.Equal(statusBefore, app.Find(key)!.Status);
        Assert.Empty(await trio.Net.ClientFor(keys).FetchAsync(CancellationToken.None));
    }

    private InstanceKeys Keys(string name)
    {
        return new KeyStore(Instances.Curve, new FixedRandomSource(99)).LoadOrCreate(trio.Net.FolderOf(name));
    }

    private DecisionRequest Stored(string folder)
    {
        return DecisionRequest.FromRecord(new RequestStore(folder).Load()[0].Record, trio.Net.Clock);
    }

    private async Task SealAndPostAsync(InstanceKeys from, InstanceKeys to, string kind, byte[] payload)
    {
        byte[] blob = Instances.Envelope.Seal(from, to.Identity("x"), kind, payload, new FixedRandomSource(41));
        await PostAsync(from, to, blob);
    }

    private async Task PostAsync(InstanceKeys from, InstanceKeys to, byte[] blob)
    {
        RelayPostResult result = await trio.Net.ClientFor(from).PostAsync(to.SigningKey, blob, CancellationToken.None);
        Assert.NotNull(result.MessageId);
    }

    /// <summary>One poll of <paramref name="app"/>: the blob is dropped (count +1, the fixed reason when given),
    /// deleted from the relay, the request (when given) and the files are unchanged, and nothing is sent.</summary>
    private async Task ExpectDroppedAsync(VerdictApp app, InstanceKeys keys, string? reason, string? key = null)
    {
        string folder = trio.Net.FolderOf(app.OwnName);
        string requestsFile = Path.Combine(folder, RequestStore.FileName);
        byte[]? before = File.Exists(requestsFile) ? File.ReadAllBytes(requestsFile) : null;
        int sentBefore = new FileOutboxStore(folder).Items.Count;
        int refusedBefore = app.RefusedCount;
        long? revisionBefore = key is null ? null : app.Find(key)!.Revision;
        int repeatsBefore = app.RepeatedVerdictCount;
        string? repeatPeerBefore = app.LastRepeatPeer;

        await app.PollOnceAsync(CancellationToken.None);

        Assert.Equal(repeatsBefore, app.RepeatedVerdictCount);
        Assert.Equal(repeatPeerBefore, app.LastRepeatPeer);
        Assert.Equal(refusedBefore + 1, app.RefusedCount);
        Assert.NotNull(app.LastRefusal);
        if (reason is not null)
        {
            Assert.Equal(reason, app.LastRefusal);
        }

        Assert.Equal(before, File.Exists(requestsFile) ? File.ReadAllBytes(requestsFile) : null);
        Assert.Equal(sentBefore, new FileOutboxStore(folder).Items.Count);
        Assert.Equal(0, app.Undelivered);
        if (key is not null)
        {
            Assert.Equal(revisionBefore, app.Find(key)!.Revision);
        }

        Assert.Empty(await trio.Net.ClientFor(keys).FetchAsync(CancellationToken.None));
    }
}

/// <summary>Job 725: the inbound caps (open requests per asker and in total) and the inbound byte budget of
/// <c>requests.json</c>. Alice decides with small caps (2 per asker, 3 in total); Bob, Carol and Dave ask.</summary>
public sealed class InboundCapTests : IDisposable
{
    private static readonly InboundCaps SmallCaps = new() { OpenPerAsker = 2, OpenTotal = 3 };

    private readonly Network net = new();
    private readonly VerdictApp bob;
    private readonly VerdictApp carol;
    private readonly VerdictApp dave;
    private VerdictApp alice;

    public InboundCapTests()
    {
        alice = net.Open("Alice", 1, caps: SmallCaps);
        bob = net.Open("Bob", 2);
        carol = net.Open("Carol", 3);
        dave = net.Open("Dave", 4);
        Network.Introduce(alice, bob, carol, dave);
    }

    public void Dispose()
    {
        net.Dispose();
    }

    // AC-1, AC-3: Bob's third open request is dropped (nothing saved, deleted from the relay, counted); Carol's
    // request is still taken.
    [Fact]
    public async Task Request_OverPerAskerCap_DroppedOtherAskerTaken()
    {
        await AskAsync(bob, alice);
        await AskAsync(bob, alice);
        await AskAsync(bob, alice);

        Assert.Equal(2, alice.Inbox.Count);
        Assert.Equal(1, alice.RefusedCount);
        Assert.Equal(RequestService.AskerFull, alice.LastRefusal);
        Assert.Equal("The proposer has too many open requests here.", RequestService.AskerFull);
        Assert.Equal(2, new RequestStore(net.FolderOf("Alice")).Load().Count);
        Assert.Empty(await net.ClientFor(Keys("Alice")).FetchAsync(CancellationToken.None));

        await AskAsync(carol, alice);

        Assert.Equal(3, alice.Inbox.Count);
        Assert.Equal(1, alice.RefusedCount);
    }

    // AC-2: once one of Bob's requests is decided (his update reaches Alice), his next request is taken again.
    [Fact]
    public async Task Request_AfterOneDecided_TakenAgain()
    {
        string first = await AskAsync(bob, alice);
        await AskAsync(bob, alice);
        Assert.Null(alice.GiveVerdict(first, "o1", null));
        await Network.PollAsync(alice, bob, alice);
        Assert.Equal(RequestStatus.Decided, alice.Find(first)!.Status);

        await AskAsync(bob, alice);

        Assert.Equal(3, alice.Inbox.Count);
        Assert.Equal(0, alice.RefusedCount);
    }

    // AC-4: with 3 open requests from others, Dave's is dropped with the total text; Alice's own sent request does
    // not count (Carol's request is still taken next to it).
    [Fact]
    public async Task Request_OverTotalCap_DroppedOwnRequestsNotCounted()
    {
        await AskAsync(alice, bob);
        await AskAsync(bob, alice);
        await AskAsync(bob, alice);
        await AskAsync(carol, alice);
        Assert.Equal(3, alice.Inbox.Count);
        Assert.Equal(0, alice.RefusedCount);

        await AskAsync(dave, alice);

        Assert.Equal(3, alice.Inbox.Count);
        Assert.Single(alice.Sent);
        Assert.Equal(1, alice.RefusedCount);
        Assert.Equal(RequestService.InboxFull, alice.LastRefusal);
        Assert.Equal("Too many open requests are waiting here.", RequestService.InboxFull);
        Assert.Empty(await net.ClientFor(Keys("Alice")).FetchAsync(CancellationToken.None));
    }

    // AC-5, AC-6, AC-7 (request): a request over the byte budget is dropped with the file unchanged; Alice's own
    // send, comment and verdict still succeed and are saved.
    [Fact]
    public async Task Request_OverByteBudget_DroppedLocalActionsStillSaved()
    {
        string key = await AskAsync(bob, alice);
        Tighten();

        await ExpectOverBudgetAsync(async () =>
        {
            Assert.Null(bob.Send(Draft(alice)).Error);
            await Network.PollAsync(bob);
        });
        Assert.Single(alice.Inbox);

        ProposeDraft draft = Draft(carol);
        (string? sent, string? error) = alice.Send(draft);
        Assert.Null(error);
        Assert.Null(alice.Comment(key, "Looking at it."));
        Assert.Null(alice.GiveVerdict(key, "o2", null));

        Assert.Single(alice.Sent, view => view.Key == sent);
        Assert.Equal("o2", alice.Find(key)!.OwnVerdictId);
        alice = net.Reopen(alice, 1, SmallCaps);
        Assert.Single(alice.Sent);
        Assert.Equal("o2", alice.Find(key)!.OwnVerdictId);
        await Network.PollAsync(alice, bob);
        Assert.Contains(bob.Find(key)!.Comments, comment => comment.Text == "Looking at it.");
        Assert.Equal(RequestStatus.Decided, bob.Find(key)!.Status);
    }

    // AC-5, AC-7 (update): an update from the asker (a comment of his) over the budget is dropped.
    [Fact]
    public async Task Update_OverByteBudget_Dropped()
    {
        string key = await AskAsync(bob, alice);
        Tighten();
        Assert.Null(bob.Comment(key, "One more thing."));

        await ExpectOverBudgetAsync(() => Network.PollAsync(bob));
        Assert.Equal(0, alice.Find(key)!.Revision);
        Assert.Empty(alice.Find(key)!.Comments);
    }

    // AC-5, AC-7 (comment): a comment to the asker over the budget is dropped.
    [Fact]
    public async Task Comment_OverByteBudget_Dropped()
    {
        string key = await AskAsync(alice, bob);
        Tighten();
        Assert.Null(bob.Comment(key, "Fine by me."));

        await ExpectOverBudgetAsync(() => Network.PollAsync(bob));
        Assert.Empty(alice.Find(key)!.Comments);
    }

    // AC-5, AC-7 (verdict): a verdict to the asker over the budget is dropped; the request stays open.
    [Fact]
    public async Task Verdict_OverByteBudget_Dropped()
    {
        string key = await AskAsync(alice, bob);
        Tighten();
        Assert.Null(bob.GiveVerdict(key, "o1", null));

        await ExpectOverBudgetAsync(() => Network.PollAsync(bob));
        Assert.Equal(RequestStatus.Open, alice.Find(key)!.Status);
    }

    // Job 826 AC-11: a suggestion to the asker over the budget is dropped.
    [Fact]
    public async Task Suggestion_OverByteBudget_Dropped()
    {
        string key = await AskAsync(alice, bob);
        Tighten();
        Assert.Null(bob.Suggest(
            key, new SuggestionDraft { Change = SuggestionChange.AddPro, OptionId = "o1", Text = "fast" }));

        await ExpectOverBudgetAsync(() => Network.PollAsync(bob));
        Assert.Empty(alice.Find(key)!.Suggestions);
    }

    // AC-5, AC-7 (reminder): a reminder from the asker over the budget is dropped.
    [Fact]
    public async Task Reminder_OverByteBudget_Dropped()
    {
        string key = await AskAsync(bob, alice);
        Tighten();
        InstanceKeys bobKeys = Keys("Bob");
        InstanceKeys aliceKeys = Keys("Alice");
        byte[] blob = Instances.Envelope.Seal(
            bobKeys, aliceKeys.Identity("x"), ReminderMessages.Kind,
            ReminderMessages.Payload(alice.Find(key)!.Id), new FixedRandomSource(41));

        await ExpectOverBudgetAsync(async () =>
        {
            RelayPostResult result = await net.ClientFor(bobKeys)
                .PostAsync(aliceKeys.SigningKey, blob, CancellationToken.None);
            Assert.NotNull(result.MessageId);
        });
        Assert.Null(new RequestStore(net.FolderOf("Alice")).Load()[0].Reminded);
    }

    // AC-8: a real store failure (a folder at requests.json.new) is not a refusal: the blob stays on the relay and
    // is taken once the store works again.
    [Fact]
    public async Task Request_StoreFails_KeptOnRelay()
    {
        string file = Path.Combine(net.FolderOf("Alice"), RequestStore.FileName);
        Directory.CreateDirectory(file + ".new");

        await AskAsync(bob, alice);

        Assert.Empty(alice.Inbox);
        Assert.Equal(0, alice.RefusedCount);
        Directory.Delete(file + ".new");
        await Network.PollAsync(alice);
        Assert.Single(alice.Inbox);
        Assert.Equal(0, alice.RefusedCount);
    }

    /// <summary><paramref name="asker"/> asks <paramref name="decider"/> (single owner) and both poll once.</summary>
    private static async Task<string> AskAsync(VerdictApp asker, VerdictApp decider)
    {
        (string? key, string? error) = asker.Send(Draft(decider));
        Assert.Null(error);
        await Network.PollAsync(asker, decider);
        return key!;
    }

    private static ProposeDraft Draft(VerdictApp decider)
    {
        ProposeDraft draft = new() { Question = "Which database?", Rule = DecisionRule.SingleOwner };
        draft.Options[0].Title = "SQLite";
        draft.Options[1].Title = "Postgres";
        draft.Deciders.Add(decider.OwnId);
        return draft;
    }

    /// <summary>Reopens Alice with a byte budget of her file's current size: any received change that grows it is
    /// over the budget.</summary>
    private void Tighten()
    {
        long size = new FileInfo(Path.Combine(net.FolderOf("Alice"), RequestStore.FileName)).Length;
        alice = net.Reopen(alice, 1, new InboundCaps { OpenPerAsker = 2, OpenTotal = 3, StoreBytes = size });
    }

    /// <summary>Runs <paramref name="deliver"/> (which puts one message for Alice on the relay), then one poll of
    /// Alice: the message is dropped with <see cref="RequestService.StoreFull"/>, the file is byte-for-byte unchanged
    /// and nothing is left on the relay.</summary>
    private async Task ExpectOverBudgetAsync(Func<Task> deliver)
    {
        string file = Path.Combine(net.FolderOf("Alice"), RequestStore.FileName);
        byte[] before = File.ReadAllBytes(file);
        int refusedBefore = alice.RefusedCount;

        await deliver();
        await alice.PollOnceAsync(CancellationToken.None);

        Assert.Equal(refusedBefore + 1, alice.RefusedCount);
        Assert.Equal(RequestService.StoreFull, alice.LastRefusal);
        Assert.Equal("The request file has no room for received messages.", RequestService.StoreFull);
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.False(File.Exists(file + ".new"));
        Assert.Empty(await net.ClientFor(Keys("Alice")).FetchAsync(CancellationToken.None));
    }

    private InstanceKeys Keys(string name)
    {
        return new KeyStore(Instances.Curve, new FixedRandomSource(99)).LoadOrCreate(net.FolderOf(name));
    }
}

/// <summary>Job 738: each asker's share of <c>requests.json</c> (<see cref="VerdictAppOptions.InboundBytesPerAsker"/>).
/// Alice decides; Bob and Carol ask. Each test measures Bob's share from Alice's file and reopens Alice with a share
/// limit set from it, so no test writes more than a few requests. The limit leaves half a request of room, so a
/// further request never fits.</summary>
public sealed class InboundShareTests : IDisposable
{
    private readonly Network net = new();
    private readonly VerdictApp bob;
    private readonly VerdictApp carol;
    private VerdictApp alice;

    public InboundShareTests()
    {
        alice = net.Open("Alice", 1);
        bob = net.Open("Bob", 2);
        carol = net.Open("Carol", 3);
        Network.Introduce(alice, bob, carol);
    }

    public void Dispose()
    {
        net.Dispose();
    }

    // AC-9: the text is fixed and holds no peer text.
    [Fact]
    public void AskerShareFull_FixedText()
    {
        Assert.Equal("The proposer has no room left here for more requests.", RequestService.AskerShareFull);
        using HttpClient http = new();
        Assert.Equal(8L * 1024 * 1024, new VerdictAppOptions
        {
            Folder = "x",
            Time = net.Clock,
            Random = new FixedRandomSource(1),
            Nonces = new FakeNonceSource(),
            Curve = Instances.Curve,
            Http = http,
        }.InboundBytesPerAsker);
    }

    // AC-1, AC-2, AC-4: Bob's request that would grow his share past the limit is dropped (file unchanged, deleted
    // from the relay, counted); a second poll takes nothing; Carol's request is still taken.
    [Fact]
    public async Task Request_OverShare_DroppedOtherAskerTaken()
    {
        await AskAsync(bob, alice);
        await AskAsync(bob, alice);
        ReopenAlice(new InboundCaps { BytesPerAsker = ShareOf(bob) + (SmallestEntry() / 2) });

        await ExpectShareFullAsync(() => SendAsync(bob));

        Assert.Equal(2, alice.Inbox.Count);
        await alice.PollOnceAsync(CancellationToken.None);
        Assert.Equal(2, alice.Inbox.Count);
        Assert.Equal(1, alice.RefusedCount);

        await AskAsync(carol, alice);

        Assert.Equal(3, alice.Inbox.Count);
        Assert.Contains(alice.Inbox, view => view.AskerName == "Carol");
        Assert.Equal(1, alice.RefusedCount);
    }

    // AC-3: Bob fills his share, then both his requests are decided (the closing updates are taken, even when they
    // grow the share past the limit); with no open request from Bob, below the open cap, his next request is still
    // dropped: closed requests keep their share.
    [Fact]
    public async Task Request_AfterAllClosed_StillDropped()
    {
        string first = await AskAsync(bob, alice);
        string second = await AskAsync(bob, alice);
        ReopenAlice(new InboundCaps { BytesPerAsker = ShareOf(bob) + (SmallestEntry() / 2) });

        Assert.Null(alice.GiveVerdict(first, "o1", null));
        Assert.Null(alice.GiveVerdict(second, "o2", null));
        await Network.PollAsync(alice, bob, alice);
        Assert.Equal(RequestStatus.Decided, alice.Find(first)!.Status);
        Assert.Equal(RequestStatus.Decided, alice.Find(second)!.Status);
        Assert.Equal(0, alice.RefusedCount);
        Assert.DoesNotContain(alice.Inbox, view => view.Status == RequestStatus.Open);

        await ExpectShareFullAsync(() => SendAsync(bob));
        Assert.Equal(2, alice.Inbox.Count);
    }

    // AC-5 (closing): with Bob already over his share (limit below his bytes), his update deciding an open request is
    // taken and saved: a peer over its share can still close its requests. With the byte budget below the change,
    // the same kind of closing update is dropped with StoreFull.
    [Fact]
    public async Task Update_ClosingOverShare_Taken()
    {
        string key = await AskAsync(bob, alice);
        string other = await AskAsync(bob, alice);
        ReopenAlice(new InboundCaps { BytesPerAsker = ShareOf(bob) - 1 });

        Assert.Null(alice.GiveVerdict(key, "o1", null));
        await Network.PollAsync(alice, bob, alice);

        Assert.Equal(RequestStatus.Decided, alice.Find(key)!.Status);
        Assert.Equal(0, alice.RefusedCount);
        Assert.Equal(RequestStatus.Decided, new RequestStore(net.FolderOf("Alice")).Load()
            .Single(stored => stored.Record.Id == alice.Find(key)!.Id).Record.Status);

        string file = Path.Combine(net.FolderOf("Alice"), RequestStore.FileName);
        // Another random seed, so Alice's new outbox ids do not repeat those of her first verdict.
        alice = net.Reopen(
            alice, 5, new InboundCaps { BytesPerAsker = ShareOf(bob) - 1, StoreBytes = new FileInfo(file).Length });
        Assert.Null(alice.GiveVerdict(other, "o1", null));
        await Network.PollAsync(alice, bob);
        byte[] before = File.ReadAllBytes(file);

        await alice.PollOnceAsync(CancellationToken.None);

        Assert.Equal(1, alice.RefusedCount);
        Assert.Equal(RequestService.StoreFull, alice.LastRefusal);
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.Equal(RequestStatus.Open, alice.Find(other)!.Status);
        Assert.Empty(await net.ClientFor(Keys("Alice")).FetchAsync(CancellationToken.None));
    }

    // AC-5 (growing): Bob's update that adds a comment and would grow his share past the limit is dropped.
    [Fact]
    public async Task Update_GrowingOverShare_Dropped()
    {
        string key = await AskAsync(bob, alice);
        ReopenAlice(new InboundCaps { BytesPerAsker = ShareOf(bob) + 10 });
        Assert.Null(bob.Comment(key, "One more thing to weigh."));

        await ExpectShareFullAsync(() => Network.PollAsync(bob));

        Assert.Equal(0, alice.Find(key)!.Revision);
        Assert.Empty(alice.Find(key)!.Comments);
    }

    // AC-5 (not growing): with Bob over his share, an update from him that leaves the entry's size as it is (a newer
    // revision of the same request) is taken.
    [Fact]
    public async Task Update_NotGrowingOverShare_Taken()
    {
        string key = await AskAsync(bob, alice);
        ReopenAlice(new InboundCaps { BytesPerAsker = ShareOf(bob) - 1 });
        StoredRequest stored = Assert.Single(new RequestStore(net.FolderOf("Alice")).Load());
        DecisionRequest request = DecisionRequest.FromRecord(stored.Record, net.Clock);

        await PostAsync(Keys("Bob"), UpdateMessages.Kind, UpdateMessages.Payload(request, 1));
        await alice.PollOnceAsync(CancellationToken.None);

        Assert.Equal(0, alice.RefusedCount);
        Assert.Equal(1, alice.Find(key)!.Revision);
        Assert.Equal(RequestStatus.Open, alice.Find(key)!.Status);
        Assert.Empty(await net.ClientFor(Keys("Alice")).FetchAsync(CancellationToken.None));
    }

    // AC-5 (reminder): a reminder that would grow Bob's share past the limit (it stores when it came) is dropped.
    [Fact]
    public async Task Reminder_OverShare_Dropped()
    {
        string key = await AskAsync(bob, alice);
        ReopenAlice(new InboundCaps { BytesPerAsker = ShareOf(bob) });

        await ExpectShareFullAsync(() => PostAsync(
            Keys("Bob"), ReminderMessages.Kind, ReminderMessages.Payload(alice.Find(key)!.Id)));

        Assert.Null(new RequestStore(net.FolderOf("Alice")).Load()[0].Reminded);
    }

    // AC-6: Alice's own requests never count toward a share, and comments and verdicts on them are not checked
    // against it (a share limit of 1 byte).
    [Fact]
    public async Task OwnRequests_NotCounted_CommentAndVerdictTaken()
    {
        ReopenAlice(new InboundCaps { BytesPerAsker = 1 });
        string first = await AskAsync(alice, bob);
        string second = await AskAsync(alice, bob);

        Assert.Null(bob.Comment(first, "Fine by me."));
        Assert.Null(bob.GiveVerdict(second, "o1", null));
        await Network.PollAsync(bob, alice);

        Assert.Equal(0, alice.RefusedCount);
        Assert.Single(alice.Find(first)!.Comments);
        Assert.Equal(RequestStatus.Decided, alice.Find(second)!.Status);
    }

    // AC-7: with both the share and the store budget exceeded the text is the share's; the open caps are checked
    // before the share and keep their texts.
    [Fact]
    public async Task Request_ShareAndBudget_ShareTextOpenCapsFirst()
    {
        await AskAsync(bob, alice);
        long share = ShareOf(bob);
        long size = new FileInfo(Path.Combine(net.FolderOf("Alice"), RequestStore.FileName)).Length;
        ReopenAlice(new InboundCaps { BytesPerAsker = share + (SmallestEntry() / 2), StoreBytes = size });

        await ExpectShareFullAsync(() => SendAsync(bob));

        ReopenAlice(new InboundCaps { BytesPerAsker = share, OpenPerAsker = 1 });
        await SendAsync(bob);
        await alice.PollOnceAsync(CancellationToken.None);
        Assert.Equal(RequestService.AskerFull, alice.LastRefusal);

        ReopenAlice(new InboundCaps { BytesPerAsker = share, OpenTotal = 1 });
        await SendAsync(bob);
        await alice.PollOnceAsync(CancellationToken.None);
        Assert.Equal(RequestService.InboxFull, alice.LastRefusal);
        Assert.Single(alice.Inbox);
    }

    /// <summary><paramref name="asker"/> asks <paramref name="decider"/> (single owner) and both poll once.</summary>
    private static async Task<string> AskAsync(VerdictApp asker, VerdictApp decider)
    {
        (string? key, string? error) = asker.Send(Draft(decider));
        Assert.Null(error);
        await Network.PollAsync(asker, decider);
        return key!;
    }

    /// <summary><paramref name="asker"/> sends Alice a request and polls, so it waits on the relay for Alice.</summary>
    private async Task SendAsync(VerdictApp asker)
    {
        Assert.Null(asker.Send(Draft(alice)).Error);
        await Network.PollAsync(asker);
    }

    private static ProposeDraft Draft(VerdictApp decider)
    {
        ProposeDraft draft = new() { Question = "Which database?", Rule = DecisionRule.SingleOwner };
        draft.Options[0].Title = "SQLite";
        draft.Options[1].Title = "Postgres";
        draft.Deciders.Add(decider.OwnId);
        return draft;
    }

    /// <summary>The share of <paramref name="asker"/> in Alice's saved file.</summary>
    private long ShareOf(VerdictApp asker)
    {
        return new RequestStore(net.FolderOf("Alice")).Load()
            .Where(stored => stored.Record.Asker.Value == asker.OwnId)
            .Sum(RequestStore.EntryBytes);
    }

    /// <summary>The size of the smallest entry in Alice's file (one request as received); a limit that leaves half
    /// of it free has no room for another request but some for small growth.</summary>
    private long SmallestEntry()
    {
        long smallest = new RequestStore(net.FolderOf("Alice")).Load().Min(RequestStore.EntryBytes);
        Assert.True(smallest > 200);
        return smallest;
    }

    private void ReopenAlice(InboundCaps caps)
    {
        alice = net.Reopen(alice, 1, caps);
    }

    private async Task PostAsync(InstanceKeys from, string kind, byte[] payload)
    {
        InstanceKeys to = Keys("Alice");
        byte[] blob = Instances.Envelope.Seal(from, to.Identity("x"), kind, payload, new FixedRandomSource(41));
        RelayPostResult result = await net.ClientFor(from).PostAsync(to.SigningKey, blob, CancellationToken.None);
        Assert.NotNull(result.MessageId);
    }

    /// <summary>Runs <paramref name="deliver"/> (which puts one message for Alice on the relay), then one poll of
    /// Alice: the message is dropped with <see cref="RequestService.AskerShareFull"/>, the file is byte-for-byte
    /// unchanged and nothing is left on the relay.</summary>
    private async Task ExpectShareFullAsync(Func<Task> deliver)
    {
        string file = Path.Combine(net.FolderOf("Alice"), RequestStore.FileName);
        byte[] before = File.ReadAllBytes(file);
        int refusedBefore = alice.RefusedCount;

        await deliver();
        await alice.PollOnceAsync(CancellationToken.None);

        Assert.Equal(refusedBefore + 1, alice.RefusedCount);
        Assert.Equal(RequestService.AskerShareFull, alice.LastRefusal);
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.False(File.Exists(file + ".new"));
        Assert.Empty(await net.ClientFor(Keys("Alice")).FetchAsync(CancellationToken.None));
    }

    private InstanceKeys Keys(string name)
    {
        return new KeyStore(Instances.Curve, new FixedRandomSource(99)).LoadOrCreate(net.FolderOf(name));
    }
}
