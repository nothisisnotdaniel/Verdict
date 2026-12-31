using System.Globalization;
using Bunit;
using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Core.Messages;
using Verdict.Core.Relay;
using Verdict.Core.Tests.Identity;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 996: the per-participant caps on one request (<see cref="RequestService.MaxPendingSuggestions"/>
/// pending suggestions, <see cref="RequestService.MaxComments"/> comments), the proposer's <c>cap-refusal</c>
/// notice and how the sender keeps it. Alice proposes, Bob and Carol take part; every poll is one
/// <see cref="VerdictApp.PollOnceAsync"/>, never the background loop, and blobs posted by the test go straight
/// to the relay.</summary>
public sealed class ContributionCapTests : IDisposable
{
    private readonly Trio trio = new();
    private readonly Pages pages = new();

    public void Dispose()
    {
        pages.Dispose();
        trio.Dispose();
    }

    // AC-14: the caps and the new fixed texts are what the spec names.
    [Fact]
    public void Caps_AndFixedTexts()
    {
        Assert.Equal(20, RequestService.MaxPendingSuggestions);
        Assert.Equal(200, RequestService.MaxComments);
        Assert.Equal(20, RequestService.MaxCapNotices);
        Assert.Equal("You already have 20 pending suggestions on this request.", RequestService.SuggestionCapSender);
        Assert.Equal("You already have 200 comments on this request.", RequestService.CommentCapSender);
        Assert.Equal(
            "The participant already has 20 pending suggestions on this request.",
            RequestService.SuggestionCapReceived);
        Assert.Equal("The participant already has 200 comments on this request.", RequestService.CommentCapReceived);
        Assert.Equal("The cap refusal is for an unknown request.", RequestService.CapRefusalUnknown);
        Assert.Equal("The cap refusal names an unknown item.", RequestService.CapRefusalItemUnknown);
    }

    // AC-1, AC-3, AC-5, AC-8, AC-13: Bob's 20th pending suggestion is taken; his app refuses a 21st, and a 21st
    // posted past it is dropped by Alice (file unchanged, counted, one notice to Bob); Carol's is still taken, and a
    // replay of the 21st sends no second notice.
    [Fact]
    public async Task Suggestions_AtTheCap_TakenThenDropped()
    {
        string key = await AskBothAsync();
        string requestId = trio.A.Find(key)!.Id;
        for (int index = 0; index < RequestService.MaxPendingSuggestions - 1; index++)
        {
            Assert.Null(trio.B.Suggest(key, AddPro(index)));
        }

        await Network.PollAsync(trio.B, trio.A);
        Assert.Equal(RequestService.MaxPendingSuggestions - 1, PendingFrom(trio.A, key, "Bob"));

        Assert.Null(trio.B.Suggest(key, AddPro(19)));
        await Network.PollAsync(trio.B, trio.A);
        Assert.Equal(RequestService.MaxPendingSuggestions, PendingFrom(trio.A, key, "Bob"));
        Assert.Equal(0, trio.A.RefusedCount);

        byte[] bobFile = RequestsBytes("Bob");
        int bobOutbox = Outbox("Bob").Count;
        Assert.Equal(RequestService.SuggestionCapSender, trio.B.Suggest(key, AddPro(20)));
        Assert.Equal(bobFile, RequestsBytes("Bob"));
        Assert.Equal(bobOutbox, Outbox("Bob").Count);
        Assert.Equal(RequestService.MaxPendingSuggestions, trio.B.Find(key)!.Suggestions.Count);

        byte[] over = Seal("Bob", "Alice", SuggestionMessages.Kind,
            SuggestionMessages.Payload(requestId, "s21", AddProEdit("over"), null));
        await ExpectCapDroppedAsync(over, RequestService.SuggestionCapReceived, notices: 1);
        Assert.Equal(RequestService.MaxPendingSuggestions, PendingFrom(trio.A, key, "Bob"));
        CapRefusalPayload notice = CapRefusalMessages.Read(await NoticeInMailboxAsync("Bob"));
        Assert.Equal((requestId, "suggestion", "s21"), (notice.RequestId, notice.Item, notice.ItemId));

        Assert.Null(trio.C.Suggest(key, AddPro(30)));
        await Network.PollAsync(trio.C, trio.A);
        Assert.Equal(1, PendingFrom(trio.A, key, "Carol"));

        await ExpectCapDroppedAsync(over, RequestService.SuggestionCapReceived, notices: 0);
        Assert.Equal(2, trio.A.RefusedCount);

        // Bob holds no suggestion s21, so the notice for the posted one names an unknown item there.
        await trio.B.PollOnceAsync(CancellationToken.None);
        Assert.Equal((1, RequestService.CapRefusalItemUnknown), (trio.B.RefusedCount, trio.B.LastRefusal));
    }

    // AC-8: notices are limited per (sender, request, item). Bob at both caps posts MaxCapNotices + 30 over-cap
    // suggestions and as many over-cap comments, each with a fresh id: every one is dropped, counted and leaves the
    // relay, and Alice sends exactly MaxCapNotices notices for each item type, no more.
    [Fact]
    public async Task Notices_LimitedPerSenderRequestAndItem()
    {
        string key = await AskBobAsync();
        string requestId = trio.A.Find(key)!.Id;
        for (int index = 0; index < RequestService.MaxPendingSuggestions; index++)
        {
            Assert.Null(trio.B.Suggest(key, AddPro(index)));
        }

        await Network.PollAsync(trio.B, trio.A);
        Assert.Equal(RequestService.MaxPendingSuggestions, PendingFrom(trio.A, key, "Bob"));
        await PostCommentsAsync(requestId, 0, RequestService.MaxComments);
        Assert.Equal(RequestService.MaxComments, CommentsFrom(trio.A, key, "Bob"));

        // Alice's updates go out and Bob takes them, so his mailbox holds only the notices below.
        await trio.A.PollOnceAsync(CancellationToken.None);
        await DrainAsync(trio.B);
        Assert.Empty(await trio.Net.ClientFor(Keys("Alice")).FetchAsync(CancellationToken.None));
        Assert.Equal(0, trio.A.RefusedCount + trio.B.RefusedCount);

        byte[] before = RequestsBytes("Alice");
        int outbox = Outbox("Alice").Count;
        const int Over = RequestService.MaxCapNotices + 30;
        const int Batch = 40;
        for (int start = 0; start < Over; start += Batch)
        {
            for (int index = start; index < Math.Min(start + Batch, Over); index++)
            {
                string id = index.ToString(CultureInfo.InvariantCulture);
                await PostAsync("Bob", "Alice", Seal("Bob", "Alice", SuggestionMessages.Kind,
                    SuggestionMessages.Payload(requestId, "over-s" + id, AddProEdit("over"), null)));
                await PostAsync("Bob", "Alice", Seal("Bob", "Alice", CommentMessages.Kind,
                    CommentMessages.Payload(requestId, "over-c" + id, "over")));
            }

            await trio.A.PollOnceAsync(CancellationToken.None);
        }

        Assert.Empty(await trio.Net.ClientFor(Keys("Alice")).FetchAsync(CancellationToken.None));
        Assert.Equal(2 * Over, trio.A.RefusedCount);
        Assert.Equal(before, RequestsBytes("Alice"));
        IReadOnlyList<OutboxItem> items = Outbox("Alice");
        Assert.Equal(outbox + 2 * RequestService.MaxCapNotices, items.Count);
        Assert.All(items.Skip(outbox), item => Assert.Equal(Keys("Bob").SigningKey, item.RecipientKey));

        await trio.A.PollOnceAsync(CancellationToken.None);
        IReadOnlyList<CapRefusalPayload> notices = await NoticesInMailboxAsync("Bob");
        Assert.Equal(
            RequestService.MaxCapNotices, notices.Count(notice => notice.Item == CapRefusalMessages.Suggestion));
        Assert.Equal(
            RequestService.MaxCapNotices, notices.Count(notice => notice.Item == CapRefusalMessages.Comment));
        Assert.Equal(2 * RequestService.MaxCapNotices, notices.Select(notice => notice.ItemId).Distinct().Count());
        Assert.All(notices, notice => Assert.Equal(requestId, notice.RequestId));
    }

    // AC-4, AC-5: a rejected or accepted suggestion frees its slot: Bob, at the cap, can suggest once Alice answers
    // one, and Alice takes it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnsweredSuggestion_FreesItsSlot(bool accept)
    {
        string key = await AskBothAsync();
        for (int index = 0; index < RequestService.MaxPendingSuggestions; index++)
        {
            Assert.Null(trio.B.Suggest(key, AddPro(index)));
        }

        await Network.PollAsync(trio.B, trio.A);
        Assert.Equal(RequestService.SuggestionCapSender, trio.B.Suggest(key, AddPro(20)));
        string first = trio.A.Find(key)!.Suggestions[0].Id;

        Assert.Null(accept ? trio.A.AcceptSuggestion(key, first) : trio.A.RejectSuggestion(key, first, null));
        await Network.PollAsync(trio.A, trio.B);
        Assert.Equal(RequestService.MaxPendingSuggestions - 1, PendingFrom(trio.B, key, "Bob"));

        Assert.Null(trio.B.Suggest(key, AddPro(21)));
        await Network.PollAsync(trio.B, trio.A);

        Assert.Equal(RequestService.MaxPendingSuggestions, PendingFrom(trio.A, key, "Bob"));
        Assert.Equal(RequestService.MaxPendingSuggestions + 1, trio.A.Find(key)!.Suggestions.Count);
        Assert.Equal(0, trio.A.RefusedCount + trio.B.RefusedCount);
    }

    // AC-2, AC-3, AC-5, AC-7, AC-8, AC-10, AC-13: Bob's comments count over a reopened round. With 199 in his copy
    // he sends two before Alice's update comes: she takes the 200th and drops the 201st with a notice, which Bob
    // keeps as a dropped comment. Then his app refuses another, a 201st posted past it is dropped with the file
    // unchanged and noticed once, and Alice's own comment is still taken.
    [Fact]
    public async Task Comments_AtTheCap_TakenThenDropped()
    {
        string key = await AskBobAsync();
        string requestId = trio.A.Find(key)!.Id;

        await PostCommentsAsync(requestId, 0, 100);
        Assert.Null(trio.B.GiveVerdict(key, "o1", null));
        await Network.PollAsync(trio.B, trio.A);
        Assert.Equal(RequestStatus.Decided, trio.A.Find(key)!.Status);
        Assert.Null(trio.A.Reopen(key, null));
        Assert.Equal(2, trio.A.Find(key)!.Round);
        await PostCommentsAsync(requestId, 100, RequestService.MaxComments - 1);
        Assert.Equal(RequestService.MaxComments - 1, CommentsFrom(trio.A, key, "Bob"));
        await DrainAsync(trio.B);
        Assert.Equal(RequestService.MaxComments - 1, CommentsFrom(trio.B, key, "Bob"));
        Assert.Equal(0, trio.A.RefusedCount + trio.B.RefusedCount);

        Assert.Null(trio.B.Comment(key, "the 200th"));
        Assert.Null(trio.B.Comment(key, "the 201st"));
        Assert.Equal(2, Stored("Bob").CommentIds.Count(held => held.Author.Value == trio.B.OwnId));
        await Network.PollAsync(trio.B, trio.A);

        Assert.Equal(RequestService.MaxComments, CommentsFrom(trio.A, key, "Bob"));
        Assert.Equal((1, RequestService.CommentCapReceived), (trio.A.RefusedCount, trio.A.LastRefusal));
        Assert.Equal("the 200th", trio.A.Find(key)!.Comments[^1].Text);
        DateTimeOffset noticeAt = trio.Net.Clock.GetUtcNow();
        await DrainAsync(trio.B);
        Assert.Equal(RequestService.MaxComments, CommentsFrom(trio.B, key, "Bob"));
        Assert.Equal([noticeAt], trio.B.Find(key)!.DroppedComments);
        StoredRequest bobStored = Stored("Bob");
        Assert.Single(bobStored.DroppedComments);
        Assert.Single(bobStored.CommentIds);
        Assert.Equal(0, trio.B.RefusedCount);

        byte[] bobFile = RequestsBytes("Bob");
        int bobOutbox = Outbox("Bob").Count;
        Assert.Equal(RequestService.CommentCapSender, trio.B.Comment(key, "one more"));
        Assert.Equal(bobFile, RequestsBytes("Bob"));
        Assert.Equal(bobOutbox, Outbox("Bob").Count);

        byte[] over = Seal("Bob", "Alice", CommentMessages.Kind,
            CommentMessages.Payload(requestId, "posted201", "over"));
        await ExpectCapDroppedAsync(over, RequestService.CommentCapReceived, notices: 1);
        CapRefusalPayload notice = CapRefusalMessages.Read(await NoticeInMailboxAsync("Bob"));
        Assert.Equal((requestId, "comment", "posted201"), (notice.RequestId, notice.Item, notice.ItemId));
        await ExpectCapDroppedAsync(over, RequestService.CommentCapReceived, notices: 0);

        Assert.Null(trio.A.Comment(key, "the proposer's own"));
        Assert.Equal(RequestService.MaxComments + 1, trio.A.Find(key)!.Comments.Count);
        Assert.Equal(RequestService.MaxComments, CommentsFrom(trio.A, key, "Bob"));
    }

    // AC-10, AC-12: Alice's notices drop Bob's pending suggestion and his sent comment; Bob saves both, a dropped
    // suggestion counts as answered, and a new app on his folder shows them in English and German. Every other notice
    // is refused with its text, counted, and changes nothing.
    [Fact]
    public async Task Notices_TakenOnce_RefusedOtherwise()
    {
        string key = await trio.AskAsync();
        string requestId = trio.A.Find(key)!.Id;
        Assert.Null(trio.B.Suggest(key, AddPro(0)));
        Assert.Null(trio.B.Suggest(key, AddPro(1)));
        Assert.Null(trio.B.Comment(key, "a comment"));
        await Network.PollAsync(trio.B, trio.A);
        IReadOnlyList<SuggestionView> held = trio.B.Find(key)!.Suggestions;
        string pending = held[0].Id;
        string answered = held[1].Id;
        Assert.Null(trio.A.RejectSuggestion(key, answered, null));
        await Network.PollAsync(trio.A, trio.B);
        Assert.Equal(SuggestionStatus.Rejected, trio.B.Find(key)!.Suggestions[1].Status);
        string commentId = Assert.Single(Stored("Bob").CommentIds).CommentId;

        await ExpectNoticeRefusedAsync("Carol", requestId, "suggestion", pending, RequestService.CapRefusalUnknown);
        // Bob's own key is not in his peer book, so a notice from himself already fails to open.
        await ExpectNoticeRefusedAsync(
            "Bob", requestId, "suggestion", pending, "The message is signed by an unknown key.");
        await ExpectNoticeRefusedAsync("Alice", "unknown", "suggestion", pending, RequestService.CapRefusalUnknown);
        await ExpectNoticeRefusedAsync("Alice", requestId, "suggestion", "nope", RequestService.CapRefusalItemUnknown);
        await ExpectNoticeRefusedAsync(
            "Alice", requestId, "suggestion", answered, RequestService.CapRefusalItemUnknown);
        await ExpectNoticeRefusedAsync("Alice", requestId, "comment", "nope", RequestService.CapRefusalItemUnknown);
        await ExpectNoticeRefusedAsync(
            "Alice", requestId, "suggestion", commentId, RequestService.CapRefusalItemUnknown);

        int changed = 0;
        trio.B.Changed += () => Interlocked.Increment(ref changed);
        DateTimeOffset at = trio.Net.Clock.GetUtcNow();
        await PostAsync("Alice", "Bob", Seal("Alice", "Bob", CapRefusalMessages.Kind,
            CapRefusalMessages.Payload(requestId, "suggestion", pending)));
        await PostAsync("Alice", "Bob", Seal("Alice", "Bob", CapRefusalMessages.Kind,
            CapRefusalMessages.Payload(requestId, "comment", commentId)));
        await trio.B.PollOnceAsync(CancellationToken.None);
        int refused = trio.B.RefusedCount;
        Assert.True(changed > 0);
        Assert.Equal(SuggestionStatus.Dropped, trio.B.Find(key)!.Suggestions[0].Status);
        Assert.Null(trio.B.Find(key)!.Suggestions[0].Note);
        Assert.Equal([at], trio.B.Find(key)!.DroppedComments);
        StoredRequest stored = Stored("Bob");
        Assert.Empty(stored.CommentIds);
        Assert.Equal(commentId, Assert.Single(stored.DroppedComments).CommentId);
        Assert.Contains("\"status\":\"Dropped\"", File.ReadAllText(RequestsFile("Bob")), StringComparison.Ordinal);
        Assert.Equal(0, PendingFrom(trio.B, key, "Bob"));

        await ExpectNoticeRefusedAsync("Alice", requestId, "suggestion", pending, RequestService.CapRefusalItemUnknown);
        await ExpectNoticeRefusedAsync("Alice", requestId, "comment", commentId, RequestService.CapRefusalItemUnknown);
        Assert.Equal(refused + 2, trio.B.RefusedCount);

        VerdictApp bob = trio.Net.Reopen(trio.B, 2, null);
        Assert.Equal(SuggestionStatus.Dropped, bob.Find(key)!.Suggestions[0].Status);
        IRenderedComponent<RequestPage> cut = Render(bob, key);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("p.cap-dropped")), Wait.Limit);
        Assert.Equal("Dropped", cut.Find($"li.own-suggestion[data-id='{pending}'] .suggestion-status").TextContent);
        Assert.Equal(
            "The proposer dropped this suggestion: you already had 20 pending suggestions on this request.",
            cut.Find($"li.own-suggestion[data-id='{pending}'] p.cap-dropped-suggestion").TextContent);
        Assert.Single(cut.FindAll("p.cap-dropped-suggestion"));
        Assert.Equal("status", cut.Find("p.cap-dropped").GetAttribute("role"));
        Assert.Equal(
            "The proposer dropped your comment of " + Texts.English.Date(at, trio.Net.Clock)
            + ": you already had 200 comments on this request.",
            cut.Find("section.comments p.cap-dropped").TextContent);

        Assert.Null(bob.SetLanguage(VerdictSettings.LanguageGerman));
        IRenderedComponent<RequestPage> german = Render(bob, key);
        german.WaitForAssertion(() => Assert.Single(german.FindAll("p.cap-dropped")), Wait.Limit);
        Assert.Equal(
            "Verworfen", german.Find($"li.own-suggestion[data-id='{pending}'] .suggestion-status").TextContent);
        Assert.Equal(
            "Die vorschlagende Person hat diesen Vorschlag verworfen: Sie hatten zu dieser Anfrage schon 20 offene "
            + "Vorschläge.",
            german.Find("p.cap-dropped-suggestion").TextContent);
        Assert.Equal(
            "Die vorschlagende Person hat Ihren Kommentar vom "
            + new Texts(CultureInfo.GetCultureInfo("de-DE")).Date(at, trio.Net.Clock)
            + " verworfen: Sie hatten zu dieser Anfrage schon 200 Kommentare.",
            german.Find("section.comments p.cap-dropped").TextContent);
    }

    // AC-3, AC-13: at the cap, the page shows the sender's refusal in p.suggest-error and p.comment-error, in English
    // and German.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Page_ShowsTheSenderRefusals(bool inGerman)
    {
        string key = await AskBobAsync();
        string requestId = trio.A.Find(key)!.Id;
        for (int index = 0; index < RequestService.MaxPendingSuggestions; index++)
        {
            Assert.Null(trio.B.Suggest(key, AddPro(index)));
        }

        await Network.PollAsync(trio.B, trio.A);
        await PostCommentsAsync(requestId, 0, RequestService.MaxComments);
        await DrainAsync(trio.B);
        Assert.Equal(RequestService.MaxComments, CommentsFrom(trio.B, key, "Bob"));
        if (inGerman)
        {
            Assert.Null(trio.B.SetLanguage(VerdictSettings.LanguageGerman));
        }

        IRenderedComponent<RequestPage> cut = Render(trio.B, key);
        StaleClick.Click(cut, () => cut.Find(".option-slot button.suggest-add-pro"));
        StaleClick.Change(cut, () => cut.Find(".suggest-form input.suggest-text"), "one more");
        StaleClick.Click(cut, () => cut.Find("button.send-suggestion"));
        cut.WaitForAssertion(
            () => Assert.Equal(
                inGerman
                    ? "Sie haben zu dieser Anfrage schon 20 offene Vorschläge."
                    : "You already have 20 pending suggestions on this request.",
                cut.Find("p.suggest-error").TextContent),
            Wait.Limit);

        StaleClick.Change(cut, () => cut.Find("textarea.comment-text"), "one more");
        StaleClick.Click(cut, () => cut.Find("button.send-comment"));
        cut.WaitForAssertion(
            () => Assert.Equal(
                inGerman
                    ? "Sie haben zu dieser Anfrage schon 200 Kommentare."
                    : "You already have 200 comments on this request.",
                cut.Find("p.comment-error").TextContent),
            Wait.Limit);
        Assert.Equal(RequestService.MaxPendingSuggestions, trio.B.Find(key)!.Suggestions.Count);
        Assert.Equal(0, trio.B.Undelivered);
    }

    /// <summary>A asks B and C to decide by majority; the request reaches both.</summary>
    private async Task<string> AskBothAsync()
    {
        ProposeDraft draft = trio.Draft();
        draft.Rule = DecisionRule.Majority;
        draft.Consulted.Clear();
        draft.Deciders.Add(trio.C.OwnId);
        (string? key, string? error) = trio.A.Send(draft);
        Assert.Null(error);
        await Network.PollAsync(trio.A, trio.B, trio.C);
        return key!;
    }

    /// <summary>A asks B alone to decide (single owner, no one consulted); the request reaches B. Each comment
    /// Alice takes then sends one update, not two, which keeps the 200-comment tests cheap (PR #113).</summary>
    private async Task<string> AskBobAsync()
    {
        ProposeDraft draft = trio.Draft();
        draft.Rule = DecisionRule.SingleOwner;
        draft.Consulted.Clear();
        (string? key, string? error) = trio.A.Send(draft);
        Assert.Null(error);
        await Network.PollAsync(trio.A, trio.B);
        return key!;
    }

    private static SuggestionDraft AddPro(int index)
    {
        return new SuggestionDraft
        {
            Change = SuggestionChange.AddPro,
            OptionId = "o1",
            Text = "pro " + index.ToString(CultureInfo.InvariantCulture),
        };
    }

    private static SuggestionEdit AddProEdit(string text)
    {
        return new SuggestionEdit(SuggestionChange.AddPro, "o1", null, null, text);
    }

    /// <summary>Posts Bob's comments <paramref name="from"/> to <paramref name="to"/> (ids c0, c1, …) straight to
    /// Alice and has her take them, in batches below the relay's 100 per fetch; each is taken.</summary>
    private async Task PostCommentsAsync(string requestId, int from, int to)
    {
        // Below the relay's 100 listed per fetch; fewer, larger batches mean fewer of Alice's polls (PR #113).
        const int Batch = 99;
        for (int start = from; start < to; start += Batch)
        {
            for (int index = start; index < Math.Min(start + Batch, to); index++)
            {
                string id = "c" + index.ToString(CultureInfo.InvariantCulture);
                await PostAsync("Bob", "Alice", Seal("Bob", "Alice", CommentMessages.Kind,
                    CommentMessages.Payload(requestId, id, "c")));
            }

            await trio.A.PollOnceAsync(CancellationToken.None);
        }

        Assert.Equal(0, trio.A.RefusedCount);
        Assert.Empty(await trio.Net.ClientFor(Keys("Alice")).FetchAsync(CancellationToken.None));
    }

    /// <summary>Polls <paramref name="app"/> until its mailbox is empty (a bounded number of polls, never a
    /// delay).</summary>
    private async Task DrainAsync(VerdictApp app)
    {
        RelayClient client = trio.Net.ClientFor(Keys(app.OwnName));
        for (int poll = 0; poll < 10; poll++)
        {
            await app.PollOnceAsync(CancellationToken.None);
            if ((await client.FetchAsync(CancellationToken.None)).Count == 0)
            {
                return;
            }
        }

        Assert.Fail(app.OwnName + "'s mailbox did not empty in 10 polls.");
    }

    /// <summary>One poll of Alice with <paramref name="blob"/> from Bob waiting: dropped (count +1,
    /// <paramref name="reason"/>), deleted from the relay, <c>requests.json</c> byte-for-byte unchanged and
    /// <paramref name="notices"/> new outbox items, each a <c>cap-refusal</c> to Bob.</summary>
    private async Task ExpectCapDroppedAsync(byte[] blob, string reason, int notices)
    {
        await PostAsync("Bob", "Alice", blob);
        byte[] before = RequestsBytes("Alice");
        int outbox = Outbox("Alice").Count;
        int refused = trio.A.RefusedCount;

        await trio.A.PollOnceAsync(CancellationToken.None);

        Assert.Equal((refused + 1, reason), (trio.A.RefusedCount, trio.A.LastRefusal));
        Assert.Equal(before, RequestsBytes("Alice"));
        IReadOnlyList<OutboxItem> items = Outbox("Alice");
        Assert.Equal(outbox + notices, items.Count);
        Assert.All(items.Skip(outbox), item => Assert.Equal(Keys("Bob").SigningKey, item.RecipientKey));
        Assert.Empty(await trio.Net.ClientFor(Keys("Alice")).FetchAsync(CancellationToken.None));
    }

    /// <summary>A <c>cap-refusal</c> from <paramref name="from"/> to Bob is refused with <paramref name="reason"/>,
    /// counted, deleted from the relay and changes nothing on Bob's side.</summary>
    private async Task ExpectNoticeRefusedAsync(
        string from, string requestId, string item, string itemId, string reason)
    {
        await PostAsync(from, "Bob", Seal(from, "Bob", CapRefusalMessages.Kind,
            CapRefusalMessages.Payload(requestId, item, itemId)));
        byte[] before = RequestsBytes("Bob");
        int outbox = Outbox("Bob").Count;
        int refused = trio.B.RefusedCount;

        await trio.B.PollOnceAsync(CancellationToken.None);

        Assert.Equal((refused + 1, reason), (trio.B.RefusedCount, trio.B.LastRefusal));
        Assert.Equal(before, RequestsBytes("Bob"));
        Assert.Equal(outbox, Outbox("Bob").Count);
        Assert.Empty(await trio.Net.ClientFor(Keys("Bob")).FetchAsync(CancellationToken.None));
    }

    /// <summary>The payload of the newest <c>cap-refusal</c> in <paramref name="to"/>'s mailbox (Alice's poll sent
    /// it; a delivered outbox item keeps no blob), opened with <paramref name="to"/>'s keys. Deletes nothing.</summary>
    private async Task<byte[]> NoticeInMailboxAsync(string to)
    {
        InstanceKeys keys = Keys(to);
        PeerBook book = new(keys.Identity(to));
        book.Add(Keys("Alice").Identity("Alice"));
        IReadOnlyList<RelayMessage> messages = await trio.Net.ClientFor(keys).FetchAsync(CancellationToken.None);
        OpenedMessage opened = messages
            .Select(message => Instances.Envelope.Open(keys, book, message.Blob))
            .Last(message => message.Kind == CapRefusalMessages.Kind);
        return opened.Payload;
    }

    /// <summary>Every <c>cap-refusal</c> payload in <paramref name="to"/>'s mailbox, opened with its keys. Deletes
    /// nothing.</summary>
    private async Task<IReadOnlyList<CapRefusalPayload>> NoticesInMailboxAsync(string to)
    {
        InstanceKeys keys = Keys(to);
        PeerBook book = new(keys.Identity(to));
        book.Add(Keys("Alice").Identity("Alice"));
        IReadOnlyList<RelayMessage> messages = await trio.Net.ClientFor(keys).FetchAsync(CancellationToken.None);
        return messages
            .Select(message => Instances.Envelope.Open(keys, book, message.Blob))
            .Where(message => message.Kind == CapRefusalMessages.Kind)
            .Select(message => CapRefusalMessages.Read(message.Payload))
            .ToList();
    }

    /// <summary>The pending suggestions of <paramref name="author"/> the request under <paramref name="key"/> holds
    /// on <paramref name="app"/> (a participant's copy shows its own as its name).</summary>
    private static int PendingFrom(VerdictApp app, string key, string author)
    {
        return app.Find(key)!.Suggestions.Count(
            suggestion => suggestion.AuthorName == author && suggestion.Status == SuggestionStatus.Pending);
    }

    private static int CommentsFrom(VerdictApp app, string key, string author)
    {
        return app.Find(key)!.Comments.Count(comment => comment.AuthorName == author);
    }

    private byte[] Seal(string from, string to, string kind, byte[] payload)
    {
        return Instances.Envelope.Seal(Keys(from), Keys(to).Identity("x"), kind, payload, new FixedRandomSource(41));
    }

    private async Task PostAsync(string from, string to, byte[] blob)
    {
        RelayPostResult result = await trio.Net.ClientFor(Keys(from))
            .PostAsync(Keys(to).SigningKey, blob, CancellationToken.None);
        Assert.NotNull(result.MessageId);
    }

    private IRenderedComponent<RequestPage> Render(VerdictApp app, string key)
    {
        IRenderedComponent<RequestPage> cut = pages.Render<RequestPage>(app, p => p.Add(x => x.Key, key));
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("article.request-detail")), Wait.Limit);
        return cut;
    }

    private StoredRequest Stored(string name)
    {
        return Assert.Single(new RequestStore(trio.Net.FolderOf(name)).Load());
    }

    private string RequestsFile(string name)
    {
        return Path.Combine(trio.Net.FolderOf(name), RequestStore.FileName);
    }

    private byte[] RequestsBytes(string name)
    {
        return File.ReadAllBytes(RequestsFile(name));
    }

    private IReadOnlyList<OutboxItem> Outbox(string name)
    {
        return new FileOutboxStore(trio.Net.FolderOf(name)).Items;
    }

    private InstanceKeys Keys(string name)
    {
        return new KeyStore(Instances.Curve, new FixedRandomSource(99)).LoadOrCreate(trio.Net.FolderOf(name));
    }
}
