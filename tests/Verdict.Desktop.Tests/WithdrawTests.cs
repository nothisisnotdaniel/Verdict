using System.Buffers.Text;
using System.Text.Json;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Core.Messages;
using Verdict.Core.Relay;
using Verdict.Core.Tests.Identity;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 1112: the proposer withdraws an open request. Alice asks, Bob decides, Carol is consulted; each test
/// has its own instances, relay, fake clock and temp folder. Every wait is for a named state of the markup, bounded by
/// <see cref="Wait.Limit"/>.</summary>
public sealed class WithdrawTests : IDisposable
{
    private const string NotOpen = "The request is not open.";
    private const string Reason = "Settled by phone.";

    private static readonly string[] Controls =
        ["button.withdraw", ".withdraw-step", ".withdraw-confirm", ".withdraw-cancel", ".withdraw-reason"];

    private readonly Trio trio = new();
    private readonly Pages pages = new();

    public void Dispose()
    {
        pages.Dispose();
        trio.Dispose();
    }

    // AC-1, AC-6, AC-7: Withdraw and Cancel save nothing, Cancel drops the reason, and confirming saves.
    [Fact]
    public async Task Page_CancelChangesNothing_ConfirmSavesWithdrawn()
    {
        string key = await trio.AskAsync();
        byte[] before = RequestsBytes();
        List<string> outbox = OutboxIds();
        BunitContext context = pages.For(trio.A);
        IRenderedComponent<RequestPage> cut = context.Render<RequestPage>(p => p.Add(x => x.Key, key));
        Assert.Empty(cut.FindAll(".withdraw-step"));
        Assert.Equal("Withdraw", cut.Find("button.withdraw").TextContent);

        OpenStep(cut);

        Assert.Empty(cut.FindAll("button.withdraw"));
        Assert.Equal("Withdraw this request? It cannot be reopened.", cut.Find(".withdraw-question").TextContent);
        Assert.Equal("Reason (optional)", cut.Find(".withdraw-reason").GetAttribute("aria-label"));
        Assert.Equal("Withdraw", cut.Find(".withdraw-confirm").TextContent);
        Assert.Equal("Cancel", cut.Find(".withdraw-cancel").TextContent);
        cut.WaitForAssertion(() => Assert.Single(FocusCalls(context)), Wait.Limit);
        Assert.Equal(
            cut.Find(".withdraw-cancel").GetAttribute("blazor:elementreference"),
            FocusCalls(context)[0].Arguments[0] is ElementReference reference ? reference.Id : null);

        StaleClick.Change(cut, () => cut.Find(".withdraw-reason"), Reason);
        StaleClick.Click(cut, () => cut.Find(".withdraw-cancel"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button.withdraw")), Wait.Limit);
        Assert.Empty(cut.FindAll(".withdraw-step"));
        Assert.Equal(before, RequestsBytes());
        Assert.Equal(outbox, OutboxIds());
        Assert.Equal(RequestStatus.Open, trio.A.Find(key)!.Status);

        OpenStep(cut);
        Assert.Equal("", cut.Find(".withdraw-reason").GetAttribute("value") ?? "");
        StaleClick.Change(cut, () => cut.Find(".withdraw-reason"), Reason);
        StaleClick.Click(cut, () => cut.Find(".withdraw-confirm"));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".withdrawn-banner")), Wait.Limit);
        AssertNoControls(cut);
        Assert.Empty(cut.FindAll(".withdraw-error"));
        RequestRecord saved = Assert.Single(new RequestStore(trio.Net.FolderOf("Alice")).Load()).Record;
        Assert.Equal(RequestStatus.Withdrawn, saved.Status);
        Assert.Equal(Reason, Assert.Single(saved.Comments).Text);
    }

    // AC-1, AC-5: only the proposer sees Withdraw, and only while the request is open.
    [Theory]
    [InlineData(RequestStatus.Open)]
    [InlineData(RequestStatus.Decided)]
    [InlineData(RequestStatus.Undecided)]
    [InlineData(RequestStatus.Withdrawn)]
    public async Task Page_OnlyProposerOfOpenRequestSeesWithdraw(RequestStatus status)
    {
        string key = await InStatusAsync(status);

        Assert.Equal(status == RequestStatus.Open ? 1 : 0, Render(trio.A, key).FindAll("button.withdraw").Count);
        AssertNoControls(Render(trio.B, key));
        AssertNoControls(Render(trio.C, key));
    }

    // AC-5: refusals save and send nothing; the participants' own copies stay open too.
    [Fact]
    public async Task Withdraw_NotTheProposer_Refused()
    {
        string key = await trio.AskAsync();

        foreach ((VerdictApp app, string name) in new[] { (trio.B, "Bob"), (trio.C, "Carol") })
        {
            byte[] before = RequestsBytes(name);
            Assert.Equal(RequestService.WithdrawNotAsker, app.Withdraw(key, Reason));
            Assert.Equal(before, RequestsBytes(name));
            Assert.Empty(Outbox(name));
        }

        Assert.Equal("Only the proposer can withdraw a request.", RequestService.WithdrawNotAsker);
        Assert.Equal("The request is not known.", trio.A.Withdraw("none", null));
    }

    // AC-5: a closed request cannot be withdrawn.
    [Theory]
    [InlineData(RequestStatus.Decided)]
    [InlineData(RequestStatus.Undecided)]
    [InlineData(RequestStatus.Withdrawn)]
    public async Task Withdraw_Closed_Refused(RequestStatus status)
    {
        string key = await InStatusAsync(status);
        byte[] before = RequestsBytes();
        List<string> outbox = OutboxIds();

        Assert.Equal(NotOpen, trio.A.Withdraw(key, Reason));

        Assert.Equal(before, RequestsBytes());
        Assert.Equal(outbox, OutboxIds());
    }

    // AC-5: a draft, which the model alone would withdraw, keeps Discard.
    [Fact]
    public void Withdraw_Draft_Refused()
    {
        using Solo solo = new();
        solo.Drop("a1.json", IntakeTests.Pushed("Which database?", "SQLite", "Postgres"));
        Assert.Equal(1, solo.App.TakeIntake());

        Assert.Equal(NotOpen, solo.App.Withdraw(Assert.Single(solo.App.Drafts).Key, Reason));

        Assert.Equal(RequestStatus.Draft, Assert.Single(solo.App.Drafts).Status);
        Assert.Empty(Assert.Single(solo.App.Drafts).Comments);
    }

    // AC-2, AC-10: the other participants get the withdrawal and the reason, see the banner and can answer no more.
    [Fact]
    public async Task Participants_GetWithdrawalAndReason_AndCannotAnswer()
    {
        ProposeDraft draft = trio.Draft();
        draft.Rule = DecisionRule.SingleOwner;
        string key = await AskAsync(draft);
        IRenderedComponent<RequestPage> atBob = Render(trio.B, key);
        Assert.Single(atBob.FindAll("button.give-verdict"));

        Assert.Null(trio.A.Withdraw(key, "Settled\u202E by phone."));
        await Network.PollAsync(trio.A, trio.B, trio.C);

        atBob.WaitForAssertion(() => Assert.Single(atBob.FindAll(".withdrawn-banner")), Wait.Limit);
        foreach (IRenderedComponent<RequestPage> cut in new[] { Render(trio.A, key), atBob, Render(trio.C, key) })
        {
            Assert.Equal("The proposer withdrew this request.", cut.Find(".withdrawn-banner").TextContent);
            Assert.Equal("Withdrawn", cut.Find(".status .status-pill").TextContent);
            IElement last = cut.FindAll(".comment")[^1];
            Assert.StartsWith("Alice", last.QuerySelector(".comment-author")!.TextContent, StringComparison.Ordinal);
            Assert.Equal("Settled\uFFFD by phone.", last.QuerySelector(".comment-body")!.TextContent);
            foreach (string gone in new[]
            {
                ".reopen", ".send-comment", ".comment-text", ".give-verdict", ".option-radio", ".suggest-tools",
                ".suggest-add-option", ".accept-suggestion", ".resend-verdict", ".asker-decide",
            })
            {
                Assert.Empty(cut.FindAll(gone));
            }
        }

        foreach (VerdictApp app in new[] { trio.B, trio.C })
        {
            Assert.Equal(RequestStatus.Withdrawn, app.Find(key)!.Status);
            Assert.Equal(NotOpen, app.GiveVerdict(key, "o1", null));
            Assert.Equal(NotOpen, app.Comment(key, "Wait!"));
            Assert.Equal(0, app.RefusedCount);
        }
    }

    // AC-10: the banner in German, the same for the proposer and a participant.
    [Fact]
    public async Task Banner_InGerman()
    {
        string key = await trio.AskAsync();
        Assert.Null(trio.A.Withdraw(key, null));
        await Network.PollAsync(trio.A, trio.B);

        foreach (VerdictApp app in new[] { trio.A, trio.B })
        {
            Assert.Null(app.SetLanguage(VerdictSettings.LanguageGerman));
            Assert.Equal(
                "Die vorschlagende Person hat diese Anfrage zurückgezogen.",
                Render(app, key).Find(".withdrawn-banner").TextContent);
        }
    }

    // AC-7, AC-12: one revision step and one update per other participant that carries the status and the reason, in
    // the shape docs/messages.md lists; a blank reason adds no comment.
    [Theory]
    [InlineData(Reason, 1)]
    [InlineData(null, 0)]
    [InlineData(" \n\t ", 0)]
    public async Task Withdraw_OneRevisionAndOneUpdateEach(string? reason, int comments)
    {
        string key = await trio.AskAsync();
        long revision = trio.A.Find(key)!.Revision;
        List<string> before = OutboxIds();

        Assert.Null(trio.A.Withdraw(key, reason));

        RequestView view = trio.A.Find(key)!;
        Assert.Equal((RequestStatus.Withdrawn, revision + 1), (view.Status, view.Revision));
        Assert.Equal(comments, view.Comments.Count);
        List<OutboxItem> sent = Outbox("Alice").Where(item => !before.Contains(item.Id)).ToList();
        Assert.Equal(
            new[] { trio.B.OwnId, trio.C.OwnId }.Order(StringComparer.Ordinal),
            sent.Select(item => Base64Url.EncodeToString(item.RecipientKey)).Order(StringComparer.Ordinal));

        OutboxItem toBob = sent.Single(item => Base64Url.EncodeToString(item.RecipientKey) == trio.B.OwnId);
        InstanceKeys bob = Keys("Bob");
        PeerBook book = new(bob.Identity("Bob"));
        book.Add(Keys("Alice").Identity("Alice"));
        OpenedMessage opened = Instances.Envelope.Open(bob, book, toBob.Blob);
        Assert.Equal(UpdateMessages.Kind, opened.Kind);
        using JsonDocument json = JsonDocument.Parse(opened.Payload);
        Assert.Equal(
            new[]
            {
                "answered", "comments", "deadline", "decidedAt", "decidedByAsker", "decidedOption", "escalatedAt",
                "pastRounds", "requestId", "revision", "round", "status",
            },
            json.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        JsonElement[] carried = json.RootElement.GetProperty("comments").EnumerateArray().ToArray();
        Assert.Equal(comments, carried.Length);
        Assert.All(carried, comment =>
        {
            Assert.Equal(["at", "author", "text"], comment.EnumerateObject().Select(p => p.Name).Order());
            Assert.Equal(trio.A.OwnId, comment.GetProperty("author").GetString());
            Assert.Equal(reason, comment.GetProperty("text").GetString());
        });
    }

    // AC-8: a passed CloseUndecided deadline is applied first; the page says why nothing was withdrawn.
    [Fact]
    public async Task DeadlinePassed_CloseUndecided_RefusedOnThePage()
    {
        string key = await AskAsync(DueIn(1, DeadlineOutcome.CloseUndecided));
        IRenderedComponent<RequestPage> cut = Render(trio.A, key);
        OpenStep(cut);
        StaleClick.Change(cut, () => cut.Find(".withdraw-reason"), Reason);
        int outbox = Outbox("Alice").Count;
        trio.Net.Clock.Advance(TimeSpan.FromDays(2));

        StaleClick.Click(cut, () => cut.Find(".withdraw-confirm"));

        cut.WaitForAssertion(() => Assert.Equal(NotOpen, cut.Find(".withdraw-error").TextContent), Wait.Limit);
        Assert.Equal("alert", cut.Find(".withdraw-error").GetAttribute("role"));
        AssertNoControls(cut);
        Assert.Empty(cut.FindAll(".withdrawn-banner"));
        RequestRecord saved = Assert.Single(new RequestStore(trio.Net.FolderOf("Alice")).Load()).Record;
        Assert.Equal(RequestStatus.Undecided, saved.Status);
        Assert.Empty(saved.Comments);
        Assert.Equal(outbox + 2, Outbox("Alice").Count);
        await Network.PollAsync(trio.A, trio.B);
        Assert.Equal(RequestStatus.Undecided, trio.B.Find(key)!.Status);
    }

    // AC-5, AC-8: a passed Escalate deadline is applied first, and the escalated request can still be withdrawn.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeadlinePassed_Escalate_Withdrawn(bool applied)
    {
        string key = await AskAsync(DueIn(1, DeadlineOutcome.Escalate));
        IRenderedComponent<RequestPage> cut = Render(trio.A, key);
        trio.Net.Clock.Advance(TimeSpan.FromDays(2));
        if (applied)
        {
            trio.A.CheckDeadlines();
            cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".escalated")), Wait.Limit);
        }

        OpenStep(cut);
        StaleClick.Click(cut, () => cut.Find(".withdraw-confirm"));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".withdrawn-banner")), Wait.Limit);
        Assert.Empty(cut.FindAll(".escalated"));
        Assert.Equal(RequestStatus.Withdrawn, trio.A.Find(key)!.Status);
        await Network.PollAsync(trio.A, trio.B);
        Assert.Equal(RequestStatus.Withdrawn, trio.B.Find(key)!.Status);
    }

    // AC-9: a failed save keeps the request open, sends nothing and keeps the confirm step with the reason.
    [Fact]
    public async Task SaveFails_StepStaysWithTheReason()
    {
        string key = await trio.AskAsync();
        string block = Path.Combine(trio.Net.FolderOf("Alice"), RequestStore.FileName + ".new");
        Directory.CreateDirectory(block);

        IRenderedComponent<RequestPage> cut = ExpectFailure(key, Reason, RequestService.SaveFailed);

        Directory.Delete(block);
        StaleClick.Click(cut, () => cut.Find(".withdraw-confirm"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".withdrawn-banner")), Wait.Limit);
        Assert.Empty(cut.FindAll(".withdraw-error"));
        Assert.Equal(Reason, Assert.Single(trio.A.Find(key)!.Comments).Text);
    }

    // AC-9: the same when the reason makes the update too large to send.
    [Fact]
    public async Task UpdateTooLarge_StepStaysWithTheReason()
    {
        string key = await trio.AskAsync();

        ExpectFailure(key, new string('x', RelayClient.MaxBlobBytes), RequestService.TooLarge);
    }

    // AC-4, AC-11: no "Waiting" and no due date on any page of a withdrawn request; the open one shows both.
    [Theory]
    [InlineData(VerdictSettings.LanguageEnglish, "Waiting")]
    [InlineData(VerdictSettings.LanguageGerman, "Wartet")]
    public async Task Withdrawn_NoWaitingAndNoDueDate(string language, string waiting)
    {
        ProposeDraft draft = DueIn(3, DeadlineOutcome.CloseUndecided);
        string key = await AskAsync(draft);
        Assert.Null(trio.C.Suggest(key, new SuggestionDraft
        {
            Change = SuggestionChange.RenameOption, OptionId = "o2", Old = "Postgres", Text = "PostgreSQL",
        }));
        await Network.PollAsync(trio.C, trio.A, trio.C);
        foreach (VerdictApp app in new[] { trio.A, trio.B, trio.C })
        {
            Assert.Null(app.SetLanguage(language));
        }

        string due = TestCulture.Plain(trio.A.Texts.Date(draft.Deadline!.Value, trio.A.Time));
        IRenderedComponent<IComponent> sent = pages.Render<RequestList>(trio.A, p => p.Add(x => x.Mine, true));
        IRenderedComponent<IComponent> inbox = pages.Render<RequestList>(trio.C, p => p.Add(x => x.Mine, false));
        IRenderedComponent<IComponent>[] all =
            [sent, inbox, Render(trio.A, key), Render(trio.B, key), Render(trio.C, key)];
        Assert.All(all, cut => Assert.Contains(waiting, cut.Markup, StringComparison.Ordinal));
        Assert.All(all.Skip(1), cut => Assert.Contains(due, TextOf(cut), StringComparison.Ordinal));
        Assert.Single(all[4].FindAll(".own-suggestion .suggestion-status"));

        Assert.Null(trio.A.Withdraw(key, null));
        await Network.PollAsync(trio.A, trio.B, trio.C);

        string withdrawn = trio.A.Texts.Get("StatusWithdrawn");
        Assert.All(all, cut => cut.WaitForAssertion(
            () =>
            {
                Assert.Contains(withdrawn, cut.FindAll(".status-pill").Select(pill => pill.TextContent));
                Assert.DoesNotContain(waiting, cut.Markup, StringComparison.Ordinal);
                Assert.DoesNotContain(due, TextOf(cut), StringComparison.Ordinal);
            },
            Wait.Limit));
        sent.WaitForAssertion(
            () => Assert.Equal("—", sent.Find($"tr[data-id='{trio.B.OwnId}'] .answer").TextContent.Trim()),
            Wait.Limit);
        Assert.Single(all[2].FindAll(".suggestion"));
        Assert.Empty(all[2].FindAll(".suggestion-status"));
        Assert.Single(all[4].FindAll(".own-suggestion"));
        Assert.Empty(all[4].FindAll(".suggestion-status"));
    }

    // AC-11: an answer given before the withdrawal still shows, for the proposer and for a participant.
    [Fact]
    public async Task Withdrawn_GivenAnswersStillShow()
    {
        ProposeDraft draft = trio.Draft();
        draft.Rule = DecisionRule.AllAgree;
        draft.Consulted.Clear();
        draft.Deciders.Add(trio.C.OwnId);
        string key = await AskAsync(draft);
        Assert.Null(trio.B.GiveVerdict(key, "o1", null));
        await Network.PollAsync(trio.B, trio.A);
        Assert.Null(trio.A.Withdraw(key, null));
        await Network.PollAsync(trio.A, trio.B, trio.C);

        IRenderedComponent<RequestList> sent = pages.Render<RequestList>(trio.A, p => p.Add(x => x.Mine, true));
        Assert.Equal("SQLite", sent.Find($"tr[data-id='{trio.B.OwnId}'] .answer").TextContent.Trim());
        Assert.Equal("—", sent.Find($"tr[data-id='{trio.C.OwnId}'] .answer").TextContent.Trim());
        foreach (VerdictApp app in new[] { trio.A, trio.C })
        {
            IRenderedComponent<RequestPage> cut = Render(app, key);
            Assert.Equal(
                "Answered", cut.Find($".participant-chip[data-id='{trio.B.OwnId}'] .chip-state").TextContent);
            Assert.Empty(cut.FindAll($".participant-chip[data-id='{trio.C.OwnId}'] .chip-state"));
        }
    }

    // A confirm step left open while the request is decided does not come back when it is reopened.
    [Fact]
    public async Task OpenStep_ClosesWithTheRequest()
    {
        ProposeDraft draft = trio.Draft();
        draft.Rule = DecisionRule.SingleOwner;
        string key = await AskAsync(draft);
        IRenderedComponent<RequestPage> cut = Render(trio.A, key);
        OpenStep(cut);
        StaleClick.Change(cut, () => cut.Find(".withdraw-reason"), Reason);

        Assert.Null(trio.B.GiveVerdict(key, "o1", null));
        await Network.PollAsync(trio.B, trio.A);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".decided-banner")), Wait.Limit);
        AssertNoControls(cut);
        StaleClick.Click(cut, () => cut.Find("button.reopen"));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button.withdraw")), Wait.Limit);
        Assert.Empty(cut.FindAll(".withdraw-step"));
    }

    private static void OpenStep(IRenderedComponent<RequestPage> cut)
    {
        StaleClick.Click(cut, () => cut.Find("button.withdraw"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".withdraw-cancel")), Wait.Limit);
    }

    private static void AssertNoControls(IRenderedComponent<RequestPage> cut)
    {
        Assert.All(Controls, control => Assert.Empty(cut.FindAll(control)));
    }

    private static string TextOf(IRenderedComponent<IComponent> cut)
    {
        return TestCulture.Plain(string.Concat(cut.Nodes.Select(node => node.TextContent)));
    }

    private static List<JSRuntimeInvocation> FocusCalls(BunitContext context)
    {
        return context.JSInterop.Invocations.Where(call => call.Identifier.EndsWith("focus")).ToList();
    }

    /// <summary>Confirms with <paramref name="reason"/> on Alice's page while it cannot succeed: the request stays
    /// open and unchanged, nothing is sent, and the step shows <paramref name="error"/> and keeps the reason.</summary>
    private IRenderedComponent<RequestPage> ExpectFailure(string key, string reason, string error)
    {
        byte[] before = RequestsBytes();
        List<string> outbox = OutboxIds();
        IRenderedComponent<RequestPage> cut = Render(trio.A, key);
        OpenStep(cut);
        StaleClick.Change(cut, () => cut.Find(".withdraw-reason"), reason);
        StaleClick.Click(cut, () => cut.Find(".withdraw-confirm"));

        cut.WaitForAssertion(() => Assert.Equal(error, cut.Find(".withdraw-error").TextContent), Wait.Limit);
        Assert.Equal("alert", cut.Find(".withdraw-error").GetAttribute("role"));
        Assert.Single(cut.FindAll(".withdraw-confirm"));
        Assert.Equal(reason, cut.Find(".withdraw-reason").GetAttribute("value"));
        Assert.Equal(before, RequestsBytes());
        Assert.Equal(outbox, OutboxIds());
        Assert.Equal(RequestStatus.Open, trio.A.Find(key)!.Status);
        Assert.Empty(trio.A.Find(key)!.Comments);
        return cut;
    }

    /// <summary>A request of Alice that is synced in <paramref name="status"/> on all three instances.</summary>
    private async Task<string> InStatusAsync(RequestStatus status)
    {
        ProposeDraft draft = DueIn(1, DeadlineOutcome.CloseUndecided);
        draft.Rule = DecisionRule.SingleOwner;
        string key = await AskAsync(draft);
        switch (status)
        {
            case RequestStatus.Decided:
                Assert.Null(trio.B.GiveVerdict(key, "o1", null));
                break;
            case RequestStatus.Undecided:
                trio.Net.Clock.Advance(TimeSpan.FromDays(2));
                trio.A.CheckDeadlines();
                break;
            case RequestStatus.Withdrawn:
                Assert.Null(trio.A.Withdraw(key, null));
                break;
            default:
                break;
        }

        await Network.PollAsync(trio.B, trio.A, trio.B, trio.C);
        Assert.All(new[] { trio.A, trio.B, trio.C }, app => Assert.Equal(status, app.Find(key)!.Status));
        return key;
    }

    private ProposeDraft DueIn(int days, DeadlineOutcome outcome)
    {
        ProposeDraft draft = trio.Draft();
        draft.Deadline = trio.Net.Clock.GetUtcNow().AddDays(days);
        draft.Outcome = outcome;
        return draft;
    }

    private async Task<string> AskAsync(ProposeDraft draft)
    {
        (string? key, string? error) = trio.A.Send(draft);
        Assert.Null(error);
        await Network.PollAsync(trio.A, trio.B, trio.C);
        return key!;
    }

    private IRenderedComponent<RequestPage> Render(VerdictApp app, string key)
    {
        IRenderedComponent<RequestPage> cut = pages.Render<RequestPage>(app, p => p.Add(x => x.Key, key));
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("article.request-detail")), Wait.Limit);
        return cut;
    }

    private byte[] RequestsBytes(string name = "Alice")
    {
        return File.ReadAllBytes(Path.Combine(trio.Net.FolderOf(name), RequestStore.FileName));
    }

    private IReadOnlyList<OutboxItem> Outbox(string name)
    {
        return new FileOutboxStore(trio.Net.FolderOf(name)).Items;
    }

    private List<string> OutboxIds()
    {
        return Outbox("Alice").Select(item => item.Id).ToList();
    }

    private InstanceKeys Keys(string name)
    {
        return new KeyStore(Instances.Curve, new FixedRandomSource(99)).LoadOrCreate(trio.Net.FolderOf(name));
    }
}
