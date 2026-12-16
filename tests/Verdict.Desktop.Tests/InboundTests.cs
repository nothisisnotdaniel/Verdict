using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Core.Messages;
using Verdict.Core.Relay;
using Verdict.Core.Tests.Identity;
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
            trio.B, bobKeys, "The comment is for a request this instance did not ask.", key);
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

        await ExpectDroppedAsync(trio.B, bobKeys, "The verdict is for a request this instance did not ask.", key);
    }

    // Review round 1: a verdict has no id or counter, so once a decider's verdict is taken every later verdict
    // from that decider (a replay of it, or another option) is dropped, and the asker keeps the first.
    [Fact]
    public async Task Verdict_ReplayedOrChanged_Dropped()
    {
        AskDraft draft = trio.Draft();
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

        await SealAndPostAsync(bobKeys, aliceKeys, SignedVerdicts.Kind, SignedVerdicts.Payload(id, 1, "o2", null));
        await ExpectDroppedAsync(trio.A, aliceKeys, VerdictApp.VerdictKnown, key);
        await SealAndPostAsync(bobKeys, aliceKeys, SignedVerdicts.Kind, SignedVerdicts.Payload(id, 1, "o1", "First."));
        await ExpectDroppedAsync(trio.A, aliceKeys, VerdictApp.VerdictKnown, key);

        Assert.Equal("SQLite", Bob(key!).Answer);
        Assert.Equal(RequestStatus.Open, trio.A.Find(key!)!.Status);
    }

    // Job 709 AC-12: after the asker reopens a request, a verdict for the earlier round (a late or replayed one) is
    // dropped and counted as refused; the new round stays open.
    [Fact]
    public async Task Verdict_ForEarlierRound_Dropped()
    {
        AskDraft draft = trio.Draft();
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
    }

    [Fact]
    public async Task UnknownKind_Dropped()
    {
        await SealAndPostAsync(aliceKeys, bobKeys, "gossip", [1]);

        await ExpectDroppedAsync(trio.B, bobKeys, "The message kind is not known.");
    }

    private ParticipantView Bob(string key)
    {
        return trio.A.Find(key)!.Participants.Single(person => person.Id == trio.B.OwnId);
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

        await app.PollOnceAsync(CancellationToken.None);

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
