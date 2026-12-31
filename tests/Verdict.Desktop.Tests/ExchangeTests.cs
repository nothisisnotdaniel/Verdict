using System.Buffers.Text;
using System.Text.Json.Nodes;
using Bunit;
using Microsoft.Extensions.Time.Testing;
using Verdict.Core;
using Verdict.Core.Relay;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Three instances on one in-memory relay (AC-3 to AC-6, AC-9); each poll is one
/// <see cref="VerdictApp.PollOnceAsync"/>, never the background loop.</summary>
public sealed class ExchangeTests : IDisposable
{
    private readonly Trio trio = new();

    public void Dispose()
    {
        trio.Dispose();
    }

    // AC-3: the sent request is stored in requests.json and one sealed request per participant other than the
    // asker waits in outbox.json; the id is 16 random bytes from IRandomSource, base64url.
    [Fact]
    public void Send_StoresRequestAndEnqueuesOnePerOtherParticipant()
    {
        using Network net = new();
        RecordingRandomSource random = new(9);
        VerdictApp a = net.Open("Alice", 9, random);
        VerdictApp b = net.Open("Bob", 2);
        VerdictApp c = net.Open("Carol", 3);
        Network.Introduce(a, b, c);
        ProposeDraft draft = new() { Question = "Q?", Rule = DecisionRule.AllAgree };
        draft.Options[0].Title = "One";
        draft.Options[1].Title = "Two";
        draft.Deciders.Add(a.OwnId);
        draft.Deciders.Add(b.OwnId);
        draft.Consulted.Add(c.OwnId);

        (string? key, string? error) = a.Send(draft);

        Assert.Null(error);
        RequestView sent = Assert.Single(a.Sent);
        Assert.Equal(key, sent.Key);
        Assert.Contains(random.Draws16, draw => Base64Url.EncodeToString(draw) == sent.Id);
        Assert.Equal(16, Base64Url.DecodeFromChars(sent.Id).Length);
        StoredRequest stored = Assert.Single(new RequestStore(net.FolderOf("Alice")).Load());
        Assert.Equal(sent.Id, stored.Record.Id);
        FileOutboxStore outbox = new(net.FolderOf("Alice"));
        Assert.Equal(2, outbox.Items.Count);
        Assert.All(outbox.Items, item => Assert.Equal(OutboxState.NotYetDelivered, item.State));
        Assert.Equal(
            new[] { b.OwnId, c.OwnId }.Order(StringComparer.Ordinal),
            outbox.Items.Select(item => Base64Url.EncodeToString(item.RecipientKey)).Order(StringComparer.Ordinal));
        Assert.Equal(2, a.Undelivered);
    }

    // Job 735 AC-9: a request sent from the Propose page reaches the decider, and the sender's requests.json keeps
    // its format: version 5 with the record's field "asker".
    [Fact]
    public async Task ProposePage_Send_ReachesDeciderAndKeepsRequestsFormat()
    {
        using Pages pages = new();
        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(trio.A);
        IRenderedComponent<RequestList> inbox = pages.Render<RequestList>(trio.B, p => p.Add(x => x.Mine, false));
        cut.Find("input.question").Input("Which cache?");
        cut.FindAll("input.option-title")[0].Input("Redis");
        cut.FindAll("input.option-title")[1].Input("Memcached");
        cut.Find($"li.person[data-id='{trio.B.OwnId}'] input.role-decides").Change(true);
        cut.Find("button.send").Click();
        Assert.Empty(cut.FindAll(".error"));

        await Network.PollAsync(trio.A, trio.B);
        inbox.WaitForAssertion(() => Assert.Single(inbox.FindAll("span.status-pill")), Wait.Limit);
        RequestView received = Assert.Single(trio.B.Inbox);
        Assert.Equal("Which cache?", received.Question);

        string path = Path.Combine(trio.Net.FolderOf("Alice"), RequestStore.FileName);
        JsonObject file = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.Equal(RequestStore.Version, (int)file["version"]!);
        JsonObject record = file["requests"]![0]!["record"]!.AsObject();
        Assert.Equal(trio.A.OwnId, (string)record["asker"]!);
    }

    // AC-3: a request whose sealed message would pass the blob limit is refused; nothing stored or enqueued.
    [Fact]
    public void Send_TooLarge_RefusedNothingStored()
    {
        ProposeDraft draft = trio.Draft();
        draft.Context = new string('x', 20_000);
        draft.Options[0].Pros = string.Join('\n', Enumerable.Repeat(new string('p', 900), 30));
        draft.Options[1].Pros = string.Join('\n', Enumerable.Repeat(new string('q', 900), 30));

        (string? key, string? error) = trio.A.Send(draft);

        Assert.Null(key);
        Assert.Equal(RequestService.TooLarge, error);
        Assert.Empty(trio.A.Sent);
        Assert.False(File.Exists(Path.Combine(trio.Net.FolderOf("Alice"), RequestStore.FileName)));
        Assert.Empty(new FileOutboxStore(trio.Net.FolderOf("Alice")).Items);
    }

    // AC-2: a request Open refuses gives the model's text and sends nothing.
    [Fact]
    public void Send_RefusedOpen_ModelTextNothingSent()
    {
        ProposeDraft draft = trio.Draft();
        draft.Question = " ";

        (string? key, string? error) = trio.A.Send(draft);

        Assert.Null(key);
        Assert.False(string.IsNullOrEmpty(error));
        Assert.Empty(trio.A.Sent);
        Assert.Empty(new FileOutboxStore(trio.Net.FolderOf("Alice")).Items);
    }

    // AC-4: after the polls, B and C list the request with the question, context, options with pros and cons, the
    // recommendation and the asker's peer name.
    [Fact]
    public async Task Propose_ReachesDeciderAndConsulted()
    {
        string key = await trio.AskAsync();

        foreach (VerdictApp app in new[] { trio.B, trio.C })
        {
            RequestView view = Assert.Single(app.Inbox);
            Assert.Equal(key, view.Key);
            Assert.Equal("Which database?", view.Question);
            Assert.Equal("We outgrow files.\nPick one.", view.Context);
            Assert.Equal("Alice", view.AskerName);
            Assert.Equal(["SQLite", "Postgres"], view.Options.Select(option => option.Title));
            Assert.Equal(["small", "no server"], view.Options[0].Pros);
            Assert.Equal(["a server to run"], view.Options[1].Cons);
            Assert.Equal([false, true], view.Options.Select(option => option.Recommended));
            Assert.Equal(RequestStatus.Open, view.Status);
        }

        Assert.Empty(trio.A.Inbox);
        Assert.Equal(0, trio.A.Undelivered);
    }

    // AC-5: C comments, A gains it (author C, A's clock) and sends an update to B and C; B's verdict waits until
    // then; B's verdict decides at A and every instance shows Decided with the option.
    [Fact]
    public async Task CommentThenVerdict_DecidesEverywhere()
    {
        string key = await trio.AskAsync();
        Assert.Equal(RequestService.ConsultPending, trio.B.Find(key)!.VerdictBlocked);

        trio.Net.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Null(trio.C.Comment(key, "Postgres, we have ops."));
        Assert.Empty(trio.C.Find(key)!.Comments);
        await Network.PollAsync(trio.C);
        trio.Net.Clock.Advance(TimeSpan.FromMinutes(1));
        await Network.PollAsync(trio.A);

        CommentView atA = Assert.Single(trio.A.Find(key)!.Comments);
        Assert.Equal("Carol", atA.AuthorName);
        Assert.Equal(trio.Net.Clock.GetUtcNow(), atA.At);
        Assert.Equal(1, trio.A.Find(key)!.Revision);

        await Network.PollAsync(trio.B, trio.C);
        foreach (VerdictApp app in new[] { trio.B, trio.C })
        {
            RequestView view = app.Find(key)!;
            Assert.Equal(1, view.Revision);
            Assert.Equal("Postgres, we have ops.", Assert.Single(view.Comments).Text);
        }

        Assert.Null(trio.B.Find(key)!.VerdictBlocked);
        string postgres = trio.B.Find(key)!.Options[1].Id;
        Assert.Null(trio.B.GiveVerdict(key, postgres, "Agreed."));
        await Network.PollAsync(trio.B, trio.A, trio.B, trio.C);

        foreach (VerdictApp app in new[] { trio.A, trio.B, trio.C })
        {
            RequestView view = app.Find(key)!;
            Assert.Equal(RequestStatus.Decided, view.Status);
            Assert.Equal("Postgres", view.DecidedTitle);
        }
    }

    // Review round 1: a verdict is final; a second one is refused and the control shows why.
    [Fact]
    public async Task Verdict_Given_IsFinal()
    {
        ProposeDraft draft = trio.Draft();
        draft.Rule = DecisionRule.AllAgree;
        draft.Consulted.Clear();
        draft.Deciders.Add(trio.C.OwnId);
        draft.Deciders.Add(trio.A.OwnId);
        (string? key, string? error) = trio.A.Send(draft);
        Assert.Null(error);
        await Network.PollAsync(trio.A, trio.B);

        Assert.Null(trio.B.GiveVerdict(key!, "o1", null));
        Assert.Equal(RequestService.VerdictGiven, trio.B.GiveVerdict(key!, "o2", null));
        Assert.Equal(RequestService.VerdictSent, trio.B.Find(key!)!.VerdictBlocked);
        Assert.True(trio.B.Find(key!)!.CanResend);
        Assert.Equal("SQLite", trio.B.Find(key!)!.OwnVerdictTitle);
        Assert.Equal(1, trio.B.Undelivered);

        await Network.PollAsync(trio.B, trio.A, trio.B);
        Assert.Equal(RequestService.VerdictGiven, trio.B.Find(key!)!.VerdictBlocked);
        Assert.False(trio.B.Find(key!)!.CanResend);
        Assert.Equal(RequestService.VerdictGiven, trio.B.GiveVerdict(key!, "o1", null));

        Assert.Null(trio.A.GiveVerdict(key!, "o2", null));
        Assert.Equal(RequestService.VerdictGiven, trio.A.GiveVerdict(key!, "o1", null));
        Assert.Equal(RequestService.VerdictGiven, trio.A.Find(key!)!.VerdictBlocked);
        Assert.Equal("Postgres", trio.A.Find(key!)!.OwnVerdictTitle);
    }

    // Job 729 AC-3: B presses Send again before it has A's update; A takes the first copy and drops the identical
    // second one without counting it as refused; once B has A's update, Send again is gone.
    [Fact]
    public async Task Verdict_SentAgain_RepeatNotRefused()
    {
        ProposeDraft draft = trio.Draft();
        draft.Rule = DecisionRule.AllAgree;
        draft.Consulted.Clear();
        draft.Deciders.Add(trio.C.OwnId);
        (string? key, string? error) = trio.A.Send(draft);
        Assert.Null(error);
        await Network.PollAsync(trio.A, trio.B, trio.C);

        Assert.Null(trio.B.GiveVerdict(key!, "o1", "Small."));
        await Network.PollAsync(trio.B);
        Assert.True(trio.B.Find(key!)!.CanResend);
        Assert.Null(trio.B.GiveVerdict(key!, "o1", "Small."));
        await Network.PollAsync(trio.B, trio.A);

        RequestView asked = trio.A.Find(key!)!;
        Assert.Single(asked.Participants, person => person.Id == trio.B.OwnId && person.Answer == "SQLite");
        StoredRequest stored = Assert.Single(new RequestStore(trio.Net.FolderOf("Alice")).Load());
        Assert.Single(stored.Record.Verdicts, verdict => verdict.Decider.Value == trio.B.OwnId);
        Assert.Equal(0, trio.A.RefusedCount);
        Assert.Null(trio.A.LastRefusal);
        Assert.Equal(RequestStatus.Open, asked.Status);

        await Network.PollAsync(trio.B);
        Assert.False(trio.B.Find(key!)!.CanResend);
        Assert.Equal(RequestService.VerdictGiven, trio.B.Find(key!)!.VerdictBlocked);
    }

    // Review round 2 (human feedback): B's clock runs 2 minutes ahead. B's verdict after the deadline on B's clock
    // reaches A before the deadline on A's clock, and A drops it; B is not locked out: it sends the same verdict
    // again once the asker has not listed it as answered, and that copy decides.
    [Fact]
    public async Task Verdict_DroppedBySkewedAsker_CanBeSentAgain()
    {
        using Network net = new();
        FakeTimeProvider bobClock = new(net.Clock.GetUtcNow() + TimeSpan.FromMinutes(2));
        bobClock.SetLocalTimeZone(TimeZoneInfo.Utc);
        VerdictApp a = net.Open("Alice", 1);
        VerdictApp b = net.Open("Bob", 2, time: bobClock);
        VerdictApp c = net.Open("Carol", 3);
        Network.Introduce(a, b, c);
        ProposeDraft draft = new()
        {
            Question = "Which database?",
            Rule = DecisionRule.ConsultThenOwner,
            Deadline = net.Clock.GetUtcNow() + TimeSpan.FromMinutes(10),
            Outcome = DeadlineOutcome.Escalate,
        };
        draft.Options[0].Title = "SQLite";
        draft.Options[1].Title = "Postgres";
        draft.Deciders.Add(b.OwnId);
        draft.Consulted.Add(c.OwnId);
        (string? key, string? error) = a.Send(draft);
        Assert.Null(error);
        await Network.PollAsync(a, b);
        string bobKey = Trio.KeyAt(b);

        net.Clock.Advance(TimeSpan.FromMinutes(9));
        bobClock.Advance(TimeSpan.FromMinutes(9));
        Assert.Null(b.GiveVerdict(bobKey, "o2", null));
        await Network.PollAsync(b, a, b);

        Assert.Equal(1, a.RefusedCount);
        Assert.Equal(RequestStatus.Open, a.Find(key!)!.Status);
        RequestView stuck = b.Find(bobKey)!;
        Assert.Equal(RequestService.VerdictSent, stuck.VerdictBlocked);
        Assert.True(stuck.CanResend);
        Assert.Equal(RequestService.VerdictGiven, b.GiveVerdict(bobKey, "o1", null));

        net.Clock.Advance(TimeSpan.FromMinutes(2));
        bobClock.Advance(TimeSpan.FromMinutes(2));
        Assert.Null(b.GiveVerdict(bobKey, "o2", null));
        await Network.PollAsync(b, a, b);

        Assert.Equal(1, a.RefusedCount);
        Assert.Equal(RequestStatus.Decided, a.Find(key!)!.Status);
        Assert.Equal("Postgres", a.Find(key!)!.DecidedTitle);
        RequestView decided = b.Find(bobKey)!;
        Assert.Equal(RequestStatus.Decided, decided.Status);
        Assert.False(decided.CanResend);
    }

    // AC-5: before the consulted person commented, the owner's verdict is refused (control disabled with reason).
    [Fact]
    public async Task Verdict_BeforeConsulted_Refused()
    {
        string key = await trio.AskAsync();
        RequestView view = trio.B.Find(key)!;

        Assert.Equal(RequestService.ConsultPending, view.VerdictBlocked);
        Assert.NotNull(trio.B.GiveVerdict(key, view.Options[0].Id, null));
        Assert.Equal(0, trio.B.Undelivered);
    }

    // AC-5: once the deadline passed, the owner may decide without the consulted comment.
    [Fact]
    public async Task Verdict_AfterDeadline_Allowed()
    {
        ProposeDraft draft = trio.Draft();
        draft.Deadline = Network.Start.AddHours(1);
        draft.Outcome = DeadlineOutcome.Escalate;
        Assert.Null(trio.A.Send(draft).Error);
        await Network.PollAsync(trio.A, trio.B);
        string key = Trio.KeyAt(trio.B);
        Assert.NotNull(trio.B.Find(key)!.VerdictBlocked);

        trio.Net.Clock.Advance(TimeSpan.FromHours(2));

        Assert.Null(trio.B.Find(key)!.VerdictBlocked);
    }

    // AC-6: the asker's Sent page shows per participant the role, delivery state, comment count and the decider's
    // answer; B and C see only which deciders answered.
    [Fact]
    public async Task Participants_ShowRoleDeliveryCommentsAnswer()
    {
        (string? key, string? error) = trio.A.Send(trio.Draft());
        Assert.Null(error);
        RequestView before = trio.A.Find(key!)!;
        Assert.All(before.Participants, person => Assert.Equal(DeliveryState.NotYetDelivered, person.Delivery));
        Assert.Equal(["Decider", "Consulted"], before.Participants.Select(person => person.Role));
        Assert.Equal("Waiting", before.Participants[0].Answer);
        Assert.Null(before.Participants[1].Answer);

        await Network.PollAsync(trio.A, trio.B, trio.C);
        Assert.All(trio.A.Find(key!)!.Participants, person => Assert.Equal(DeliveryState.Delivered, person.Delivery));
        Assert.Null(trio.C.Comment(key!, "Fine."));
        await Network.PollAsync(trio.C, trio.A, trio.B, trio.C);
        Assert.Equal(1, trio.A.Find(key!)!.Participants[1].CommentCount);
        Assert.Equal("Waiting", trio.C.Find(key!)!.Participants[0].Answer);

        Assert.Null(trio.B.GiveVerdict(key!, "o1", null));
        await Network.PollAsync(trio.B, trio.A, trio.B, trio.C);

        Assert.Equal("SQLite", trio.A.Find(key!)!.Participants[0].Answer);
        Assert.Equal("Answered", trio.C.Find(key!)!.Participants[0].Answer);
        Assert.Equal("Answered", trio.B.Find(key!)!.Participants[0].Answer);
        Assert.Equal(DeliveryState.None, trio.C.Find(key!)!.Participants[0].Delivery);
    }

    // AC-6: an outbox item the relay refused for good shows as failed.
    [Fact]
    public void Participants_RefusedDelivery_Failed()
    {
        (string? key, string? error) = trio.A.Send(trio.Draft());
        Assert.Null(error);
        string folder = trio.Net.FolderOf("Alice");
        trio.A.Dispose();
        List<OutboxItem> items = new FileOutboxStore(folder).Items.ToList();
        items[0] = OutboxItem.Restore(
            items[0].Id, items[0].RecipientKey, items[0].Blob, items[0].CreatedAt, OutboxState.Failed, 1,
            items[0].NextAttemptAt, 400, null);
        File.Delete(Path.Combine(folder, FileOutboxStore.FileName));
        new FileOutboxStore(folder).AddRange(items);

        VerdictApp reopened = trio.Net.Open("Alice", 1);

        Assert.Equal(
            [DeliveryState.NotYetDelivered, DeliveryState.Failed],
            reopened.Find(key!)!.Participants
                .Select(person => person.Delivery)
                .Order());
    }

    // AC-9: a new app on the same folder shows the same requests, comments, verdicts and revisions and still holds
    // the undelivered outbox items, which it delivers on its next poll.
    [Fact]
    public async Task Restart_KeepsStateAndDeliversOutbox()
    {
        string key = await trio.AskAsync();
        Assert.Null(trio.C.Comment(key, "Postgres."));
        await Network.PollAsync(trio.C, trio.A, trio.B, trio.C);
        Assert.Null(trio.B.GiveVerdict(key, "o2", "Yes."));
        await Network.PollAsync(trio.B, trio.A, trio.B, trio.C);
        ProposeDraft second = trio.Draft();
        second.Question = "Which cache?";
        (string? secondKey, string? error) = trio.A.Send(second);
        Assert.Null(error);
        RequestView before = trio.A.Find(key)!;
        Assert.Equal(2, trio.A.Undelivered);
        trio.A.Dispose();

        VerdictApp reopened = trio.Net.Open("Alice", 1);
        RequestView after = reopened.Find(key)!;

        Assert.Equal(RequestStatus.Decided, after.Status);
        Assert.Equal("Postgres", after.DecidedTitle);
        Assert.Equal(2, after.Revision);
        Assert.Equal(before.Revision, after.Revision);
        Assert.Equal(["Postgres."], after.Comments.Select(comment => comment.Text));
        Assert.Equal("Postgres", after.Participants[0].Answer);
        Assert.Equal(2, reopened.Sent.Count);
        Assert.Equal(2, reopened.Undelivered);
        Assert.Equal(["Bob", "Carol"], reopened.Peers.Select(peer => peer.Name));

        await Network.PollAsync(reopened, trio.B, trio.C);

        Assert.Equal(0, reopened.Undelivered);
        Assert.Equal("Which cache?", trio.B.Find(secondKey!)!.Question);
        Assert.Equal("Which cache?", trio.C.Find(secondKey!)!.Question);
    }
}
