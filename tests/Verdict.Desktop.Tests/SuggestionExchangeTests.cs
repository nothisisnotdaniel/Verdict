using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Core.Messages;
using Verdict.Core.Relay;
using Verdict.Core.Tests.Identity;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 826 AC-11: suggestions over the relay. Alice proposes; Bob and Carol decide by majority (both must
/// answer), or Bob decides and Carol is consulted; each poll is one <see cref="VerdictApp.PollOnceAsync"/>, never the
/// background loop.</summary>
public sealed class SuggestionExchangeTests : IDisposable
{
    private readonly Trio trio = new();

    public void Dispose()
    {
        trio.Dispose();
    }

    // AC-11: Carol's suggestion is one sealed message to Alice and pending on her copy; Alice accepts an option
    // change: a new round goes to everyone, the reopen time is stored and the reminder cleared, Bob's verdict
    // choice is cleared, Carol's copy shows it accepted, and Bob decides the new round.
    [Fact]
    public async Task Accept_OptionChange_NewRoundEverywhere()
    {
        string key = await AskBothAsync(72);
        Assert.NotNull(Stored("Alice").Reminded);
        Assert.Null(trio.B.GiveVerdict(key, "o1", null));
        await Network.PollAsync(trio.B, trio.A, trio.B, trio.C);
        Assert.Equal("o1", trio.B.Find(key)!.OwnVerdictId);
        int outboxBefore = Outbox("Carol");

        Assert.Null(trio.C.Suggest(key, new SuggestionDraft
        {
            Change = SuggestionChange.AddOption, Text = "MySQL", Pros = "known", Cons = "", Reason = "We run it.",
        }));

        Assert.Equal(outboxBefore + 1, Outbox("Carol"));
        SuggestionView pending = Assert.Single(trio.C.Find(key)!.Suggestions);
        Assert.Equal((SuggestionStatus.Pending, "MySQL"), (pending.Status, pending.Text));
        Assert.Empty(trio.B.Find(key)!.Suggestions);

        await Network.PollAsync(trio.C, trio.A);
        SuggestionView taken = Assert.Single(trio.A.Find(key)!.Suggestions);
        Assert.Equal((pending.Id, "Carol", "We run it."), (taken.Id, taken.AuthorName, taken.Reason));
        Assert.Null(taken.Refusal);
        trio.Net.Clock.Advance(TimeSpan.FromHours(1));
        DateTimeOffset acceptedAt = trio.Net.Clock.GetUtcNow();

        Assert.Null(trio.A.AcceptSuggestion(key, taken.Id));
        await Network.PollAsync(trio.A, trio.B, trio.C);

        Assert.Equal(acceptedAt, Stored("Alice").Reopened);
        Assert.Null(Stored("Alice").Reminded);
        foreach (VerdictApp app in new[] { trio.A, trio.B, trio.C })
        {
            RequestView view = app.Find(key)!;
            Assert.Equal((RequestStatus.Open, 2), (view.Status, view.Round));
            Assert.Equal(["SQLite", "Postgres", "MySQL"], view.Options.Select(option => option.Title));
            Assert.Equal("o3", view.Options[2].Id);
            Assert.Null(view.ArgumentsChangedAt);
        }

        Assert.Null(trio.B.Find(key)!.OwnVerdictId);
        Assert.Equal(SuggestionStatus.Accepted, Assert.Single(trio.C.Find(key)!.Suggestions).Status);

        Assert.Null(trio.B.GiveVerdict(key, "o3", null));
        Assert.Null(trio.C.GiveVerdict(key, "o3", null));
        await Network.PollAsync(trio.B, trio.C, trio.A, trio.B, trio.C);
        Assert.Equal("MySQL", trio.A.Find(key)!.DecidedTitle);
        Assert.Equal(0, trio.A.RefusedCount + trio.B.RefusedCount + trio.C.RefusedCount);
    }

    // AC-11: an accepted pro change keeps the round and Bob's verdict choice and shows the change time to the
    // participants; Carol's own suggestion stays on her copy across the update.
    [Fact]
    public async Task Accept_ProChange_KeepsRoundAndVerdict()
    {
        string key = await AskBothAsync(null);
        Assert.Null(trio.B.Suggest(key, new SuggestionDraft
        {
            Change = SuggestionChange.ChangePro, OptionId = "o1", Index = 1, Old = "no server", Text = "no daemon",
        }));
        Assert.Null(trio.C.Suggest(key, new SuggestionDraft
        {
            Change = SuggestionChange.AddCon, OptionId = "o2", Text = "costly",
        }));
        await Network.PollAsync(trio.B, trio.C, trio.A);
        Assert.Null(trio.B.GiveVerdict(key, "o1", null));
        await Network.PollAsync(trio.B, trio.A);
        string id = trio.A.Find(key)!.Suggestions.Single(suggestion => suggestion.AuthorName == "Bob").Id;
        DateTimeOffset at = trio.Net.Clock.GetUtcNow();

        Assert.Null(trio.A.AcceptSuggestion(key, id));
        await Network.PollAsync(trio.A, trio.B, trio.C);

        foreach (VerdictApp app in new[] { trio.B, trio.C })
        {
            RequestView view = app.Find(key)!;
            Assert.Equal(1, view.Round);
            Assert.Equal(["small", "no daemon"], view.Options[0].Pros);
            Assert.Equal(at, view.ArgumentsChangedAt);
        }

        Assert.Equal("o1", trio.B.Find(key)!.OwnVerdictId);
        Assert.Equal(SuggestionStatus.Accepted, Assert.Single(trio.B.Find(key)!.Suggestions).Status);
        Assert.Equal(SuggestionStatus.Pending, Assert.Single(trio.C.Find(key)!.Suggestions).Status);
        Assert.Null(Stored("Alice").Reopened);
        Assert.Equal(0, trio.A.RefusedCount + trio.B.RefusedCount + trio.C.RefusedCount);
    }

    // AC-11: a reject sends only the answer: the request does not change and Bob's copy shows the note.
    [Fact]
    public async Task Reject_SendsOnlyTheAnswer()
    {
        string key = await trio.AskAsync();
        Assert.Null(trio.B.Suggest(key, new SuggestionDraft
        {
            Change = SuggestionChange.RenameOption, OptionId = "o2", Old = "Postgres", Text = "PostgreSQL",
        }));
        await Network.PollAsync(trio.B, trio.A);
        string id = Assert.Single(trio.A.Find(key)!.Suggestions).Id;
        long revision = trio.A.Find(key)!.Revision;
        int outbox = Outbox("Alice");

        Assert.Null(trio.A.RejectSuggestion(key, id, "Keep the short name."));

        Assert.Equal(outbox + 1, Outbox("Alice"));
        Assert.Equal(revision, trio.A.Find(key)!.Revision);
        await Network.PollAsync(trio.A, trio.B, trio.C);
        SuggestionView answered = Assert.Single(trio.B.Find(key)!.Suggestions);
        Assert.Equal((SuggestionStatus.Rejected, "Keep the short name."), (answered.Status, answered.Note));
        Assert.Equal("Postgres", trio.B.Find(key)!.Options[1].Title);
        Assert.Equal(revision, trio.C.Find(key)!.Revision);
        Assert.Equal(
            "The suggestion was already answered.", trio.A.AcceptSuggestion(key, id));
    }

    // AC-11: a replayed suggestion and one from a known peer that is not a participant are dropped and counted.
    [Fact]
    public async Task Suggestion_ReplayedOrFromNonParticipant_Dropped()
    {
        ProposeDraft draft = trio.Draft();
        draft.Rule = DecisionRule.SingleOwner;
        draft.Consulted.Clear();
        (string? key, string? error) = trio.A.Send(draft);
        Assert.Null(error);
        await Network.PollAsync(trio.A, trio.B);
        string requestId = trio.A.Find(key!)!.Id;
        InstanceKeys alice = Keys("Alice");
        SuggestionEdit edit = new(SuggestionChange.AddPro, "o1", null, null, "fast");

        byte[] fromBob = Instances.Envelope.Seal(
            Keys("Bob"), alice.Identity("x"), SuggestionMessages.Kind,
            SuggestionMessages.Payload(requestId, "s1", edit, null), new FixedRandomSource(41));
        await PostAsync(Keys("Bob"), alice, fromBob);
        await trio.A.PollOnceAsync(CancellationToken.None);
        Assert.Single(trio.A.Find(key!)!.Suggestions);
        Assert.Equal(0, trio.A.RefusedCount);

        await PostAsync(Keys("Bob"), alice, fromBob);
        await trio.A.PollOnceAsync(CancellationToken.None);
        Assert.Equal((1, "The suggestion was already taken."), (trio.A.RefusedCount, trio.A.LastRefusal));

        byte[] fromCarol = Instances.Envelope.Seal(
            Keys("Carol"), alice.Identity("x"), SuggestionMessages.Kind,
            SuggestionMessages.Payload(requestId, "s2", edit, null), new FixedRandomSource(42));
        await PostAsync(Keys("Carol"), alice, fromCarol);
        await trio.A.PollOnceAsync(CancellationToken.None);
        Assert.Equal(2, trio.A.RefusedCount);
        Assert.Equal("Only a decider or a consulted person can suggest a change.", trio.A.LastRefusal);
        Assert.Single(trio.A.Find(key!)!.Suggestions);
    }

    // AC-11: a suggestion for a request the receiver did not propose, and an answer that is not from the proposer
    // or is for no pending suggestion, are dropped and counted.
    [Fact]
    public async Task WrongRequestOrAnswer_Dropped()
    {
        string key = await trio.AskAsync();
        string requestId = trio.A.Find(key)!.Id;
        SuggestionEdit edit = new(SuggestionChange.AddPro, "o1", null, null, "fast");

        await PostAsync(Keys("Carol"), Keys("Bob"), Instances.Envelope.Seal(
            Keys("Carol"), Keys("Bob").Identity("x"), SuggestionMessages.Kind,
            SuggestionMessages.Payload(requestId, "s1", edit, null), new FixedRandomSource(41)));
        await trio.B.PollOnceAsync(CancellationToken.None);
        Assert.Equal((1, RequestService.SuggestionNotProposed), (trio.B.RefusedCount, trio.B.LastRefusal));

        await PostAsync(Keys("Bob"), Keys("Carol"), Instances.Envelope.Seal(
            Keys("Bob"), Keys("Carol").Identity("x"), SuggestionAnswerMessages.Kind,
            SuggestionAnswerMessages.Payload(requestId, "s1", true, null), new FixedRandomSource(42)));
        await trio.C.PollOnceAsync(CancellationToken.None);
        Assert.Equal((1, RequestService.SuggestionAnswerUnknown), (trio.C.RefusedCount, trio.C.LastRefusal));

        await PostAsync(Keys("Alice"), Keys("Carol"), Instances.Envelope.Seal(
            Keys("Alice"), Keys("Carol").Identity("x"), SuggestionAnswerMessages.Kind,
            SuggestionAnswerMessages.Payload(requestId, "s9", false, null), new FixedRandomSource(43)));
        await trio.C.PollOnceAsync(CancellationToken.None);
        Assert.Equal((2, "The suggestion is not known."), (trio.C.RefusedCount, trio.C.LastRefusal));
        Assert.Empty(trio.C.Find(key)!.Suggestions);
    }

    // AC-11: Bob's verdict for round 1 that reaches Alice after she accepted an option change is dropped.
    [Fact]
    public async Task VerdictForTheOldRound_Dropped()
    {
        string key = await AskBothAsync(null);
        Assert.Null(trio.C.Suggest(key, new SuggestionDraft
        {
            Change = SuggestionChange.DropOption, OptionId = "o2", Old = "Postgres",
        }));
        await Network.PollAsync(trio.C, trio.A);
        string id = Assert.Single(trio.A.Find(key)!.Suggestions).Id;
        Assert.Equal(
            "Only a decider or a consulted person can suggest a change.",
            trio.A.Suggest(key, new SuggestionDraft { Change = SuggestionChange.AddPro, OptionId = "o1", Text = "x" }));

        Assert.Equal(
            "Only the asker can answer a suggestion.", trio.C.AcceptSuggestion(key, id));
        Assert.Null(trio.B.GiveVerdict(key, "o1", null));
        Assert.Equal(
            "A request needs at least two options.", trio.A.CheckSuggestion(key, id));
        Assert.Equal(
            "A request needs at least two options.", trio.A.AcceptSuggestion(key, id));
        Assert.Equal(1, trio.A.Find(key)!.Round);

        Assert.Null(trio.C.Suggest(key, new SuggestionDraft
        {
            Change = SuggestionChange.RenameOption, OptionId = "o1", Old = "SQLite", Text = "SQLite 3",
        }));
        await Network.PollAsync(trio.C, trio.A);
        string rename = trio.A.Find(key)!.Suggestions[^1].Id;
        Assert.Null(trio.A.AcceptSuggestion(key, rename));
        await Network.PollAsync(trio.B, trio.A);

        Assert.Equal((1, "The verdict is for another round."), (trio.A.RefusedCount, trio.A.LastRefusal));
        Assert.Equal((RequestStatus.Open, 2), (trio.A.Find(key)!.Status, trio.A.Find(key)!.Round));
    }

    // AC-11: a suggestion whose sealed message passes the blob limit is refused; nothing is stored or sent.
    [Fact]
    public async Task Suggest_TooLarge_Refused()
    {
        string key = await trio.AskAsync();
        string before = File.ReadAllText(Path.Combine(trio.Net.FolderOf("Bob"), RequestStore.FileName));
        int outbox = Outbox("Bob");

        string? error = trio.B.Suggest(key, new SuggestionDraft
        {
            Change = SuggestionChange.AddPro, OptionId = "o1", Text = "x", Reason = new string('r', 70_000),
        });

        Assert.Equal(RequestService.SuggestionTooLarge, error);
        Assert.Equal("The suggestion is too large to send.", RequestService.SuggestionTooLarge);
        Assert.Equal(before, File.ReadAllText(Path.Combine(trio.Net.FolderOf("Bob"), RequestStore.FileName)));
        Assert.Equal(outbox, Outbox("Bob"));
        Assert.Empty(trio.B.Find(key)!.Suggestions);
    }

    /// <summary>A asks B and C to decide by majority (both must answer); with a deadline in
    /// <paramref name="hours"/> hours, two thirds of it pass and A's reminder is sent.</summary>
    private async Task<string> AskBothAsync(int? hours)
    {
        ProposeDraft draft = trio.Draft();
        draft.Rule = DecisionRule.Majority;
        draft.Consulted.Clear();
        draft.Deciders.Add(trio.C.OwnId);
        draft.Deadline = hours is null ? null : trio.Net.Clock.GetUtcNow().AddHours(hours.Value);
        (string? key, string? error) = trio.A.Send(draft);
        Assert.Null(error);
        await Network.PollAsync(trio.A, trio.B, trio.C);
        if (hours is not null)
        {
            trio.Net.Clock.Advance(TimeSpan.FromHours(hours.Value * 2 / 3));
            trio.A.CheckDeadlines();
            await Network.PollAsync(trio.A, trio.B, trio.C);
        }

        return key!;
    }

    private StoredRequest Stored(string name)
    {
        return Assert.Single(new RequestStore(trio.Net.FolderOf(name)).Load());
    }

    private int Outbox(string name)
    {
        return new FileOutboxStore(trio.Net.FolderOf(name)).Items.Count;
    }

    private InstanceKeys Keys(string name)
    {
        return new KeyStore(Instances.Curve, new FixedRandomSource(99)).LoadOrCreate(trio.Net.FolderOf(name));
    }

    private async Task PostAsync(InstanceKeys from, InstanceKeys to, byte[] blob)
    {
        RelayPostResult result = await trio.Net.ClientFor(from).PostAsync(to.SigningKey, blob, CancellationToken.None);
        Assert.NotNull(result.MessageId);
    }
}
