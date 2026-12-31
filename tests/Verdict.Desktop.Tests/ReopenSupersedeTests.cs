using AngleSharp.Dom;
using Bunit;
using Verdict.Core;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 709: reopening a decided request across instances (AC-12), the Reopen control and past rounds on the
/// Request page (AC-13), and the Supersedes select on the Propose page (AC-14).</summary>
public sealed class ReopenSupersedeTests : IDisposable
{
    private readonly Trio trio = new();
    private readonly Pages pages = new();

    public void Dispose()
    {
        pages.Dispose();
        trio.Dispose();
    }

    // AC-12, AC-13: the asker reopens with a new deadline; every participant gets round 2 with the earlier decision,
    // the decider's earlier choice and reminder are cleared, and it decides round 2.
    [Fact]
    public async Task Reopen_ReachesParticipants_DeciderDecidesAgain()
    {
        string key = await DecidedAsync(hours: 72);
        DateTimeOffset decidedAt = trio.Net.Clock.GetUtcNow();
        Assert.NotNull(Stored("Alice").Reminded);
        Assert.NotNull(Stored("Bob").Reminded);
        trio.Net.Clock.Advance(TimeSpan.FromHours(1));
        DateTimeOffset deadline = trio.Net.Clock.GetUtcNow().AddDays(3);
        long revision = trio.A.Find(key)!.Revision;

        Assert.Null(trio.A.Reopen(key, deadline));
        await Network.PollAsync(trio.A, trio.B, trio.C);

        RequestView asker = trio.A.Find(key)!;
        Assert.Equal((RequestStatus.Open, 2, revision + 1), (asker.Status, asker.Round, asker.Revision));
        Assert.Null(Stored("Alice").Reminded);
        foreach (VerdictApp app in new[] { trio.A, trio.B, trio.C })
        {
            RequestView view = app.Find(key)!;
            Assert.Equal((RequestStatus.Open, 2, deadline), (view.Status, view.Round, view.Deadline));
            PastRoundView past = Assert.Single(view.PastRounds);
            Assert.Equal((1, "SQLite", decidedAt), (past.Round, past.Title, past.DecidedAt));
            Assert.Null(view.DecidedTitle);
        }

        RequestView bob = trio.B.Find(key)!;
        Assert.Null(bob.OwnVerdictId);
        Assert.Null(bob.VerdictBlocked);
        Assert.False(bob.ReminderDue);
        Assert.Null(Stored("Bob").Reminded);

        Assert.Null(trio.B.GiveVerdict(key, "o2", "changed my mind"));
        await Network.PollAsync(trio.B, trio.A, trio.B, trio.C);

        Assert.Equal(RequestStatus.Decided, trio.A.Find(key)!.Status);
        Assert.Equal("Postgres", trio.A.Find(key)!.DecidedTitle);
        Assert.Equal("Postgres", trio.C.Find(key)!.DecidedTitle);
        Assert.Equal(0, trio.A.RefusedCount + trio.B.RefusedCount + trio.C.RefusedCount);
    }

    // Job 722 AC-5: reopening clears the decider's verdict, so the reminder for the new round is taken again.
    [Fact]
    public async Task Reopen_ReminderForNewRound_Taken()
    {
        string key = await DecidedAsync(hours: 72);
        trio.Net.Clock.Advance(TimeSpan.FromHours(1));
        DateTimeOffset reopenedAt = trio.Net.Clock.GetUtcNow();
        DateTimeOffset deadline = reopenedAt.AddDays(3);
        Assert.Null(trio.A.Reopen(key, deadline));
        await Network.PollAsync(trio.A, trio.B, trio.C);
        Assert.Null(Stored("Bob").OwnVerdict);
        Assert.Null(Stored("Bob").Reminded);
        int refusedBefore = trio.B.RefusedCount;

        trio.Net.Clock.Advance(DeadlineSchedule.ReminderAt(reopenedAt, deadline) - reopenedAt);
        trio.A.CheckDeadlines();
        Assert.NotNull(Stored("Alice").Reminded);
        await Network.PollAsync(trio.A, trio.B);

        Assert.Equal(trio.Net.Clock.GetUtcNow(), Stored("Bob").Reminded);
        Assert.Equal(refusedBefore, trio.B.RefusedCount);
        Assert.True(trio.B.Find(key)!.ReminderDue);
    }

    // Job 724 AC-1, AC-3, AC-5: reopened ten days after the decision with a 40 h deadline, the reminder counts from
    // the reopen time R (R+20 h), not from the decision (R+16 h); the reopen time survives a restart of the asker.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reopen_LateShortDeadline_ReminderFromReopenTime(bool restart)
    {
        string key = await DecidedAsync(hours: 72);
        Assert.Null(Stored("Alice").Reopened);
        trio.Net.Clock.Advance(TimeSpan.FromDays(10));
        DateTimeOffset reopenedAt = trio.Net.Clock.GetUtcNow();
        DateTimeOffset deadline = reopenedAt.AddHours(40);
        Assert.Equal(reopenedAt.AddHours(20), DeadlineSchedule.ReminderAt(reopenedAt, deadline));

        Assert.Null(trio.A.Reopen(key, deadline));
        await Network.PollAsync(trio.A, trio.B, trio.C);
        Assert.Equal(reopenedAt, Stored("Alice").Reopened);
        Assert.Null(Stored("Bob").Reopened);
        Assert.Null(Stored("Carol").Reopened);
        VerdictApp asker = restart ? trio.Net.Open("Alice", 11) : trio.A;
        Assert.Equal(reopenedAt, Stored("Alice").Reopened);

        trio.Net.Clock.Advance(TimeSpan.FromHours(16));
        asker.CheckDeadlines();
        await Network.PollAsync(asker, trio.B);
        Assert.Null(Stored("Alice").Reminded);
        Assert.Null(Stored("Bob").Reminded);
        Assert.False(trio.B.Find(key)!.ReminderDue);

        trio.Net.Clock.Advance(TimeSpan.FromHours(4));
        asker.CheckDeadlines();
        Assert.Equal(reopenedAt.AddHours(20), Stored("Alice").Reminded);
        await Network.PollAsync(asker, trio.B, trio.C);
        Assert.Equal(reopenedAt.AddHours(20), Stored("Bob").Reminded);
        Assert.True(trio.B.Find(key)!.ReminderDue);
        Assert.Null(Stored("Carol").Reminded);
        Assert.Equal(reopenedAt, Stored("Alice").Reopened);

        asker.CheckDeadlines();
        await Network.PollAsync(asker, trio.B);
        Assert.Equal(reopenedAt.AddHours(20), Stored("Bob").Reminded);
        Assert.Equal(0, trio.B.RefusedCount);
    }

    // Job 724 AC-2: the asker who is also a decider sees its own reminder from the reopen time on, not before.
    [Fact]
    public async Task Reopen_AskerAsDecider_ReminderDueFromReopenTime()
    {
        ProposeDraft draft = trio.Draft();
        draft.Rule = DecisionRule.AllAgree;
        draft.Deciders.Add(trio.A.OwnId);
        draft.Deadline = trio.Net.Clock.GetUtcNow().AddHours(72);
        (string? sent, string? error) = trio.A.Send(draft);
        Assert.Null(error);
        string key = sent!;
        await Network.PollAsync(trio.A, trio.B, trio.C);
        Assert.Null(trio.A.GiveVerdict(key, "o1", null));
        Assert.Null(trio.B.GiveVerdict(key, "o1", null));
        await Network.PollAsync(trio.A, trio.B, trio.A, trio.B, trio.C);
        Assert.Equal(RequestStatus.Decided, trio.A.Find(key)!.Status);

        trio.Net.Clock.Advance(TimeSpan.FromDays(10));
        DateTimeOffset reopenedAt = trio.Net.Clock.GetUtcNow();
        Assert.Null(trio.A.Reopen(key, reopenedAt.AddHours(40)));
        Assert.False(trio.A.Find(key)!.ReminderDue);

        trio.Net.Clock.Advance(TimeSpan.FromHours(16));
        Assert.False(trio.A.Find(key)!.ReminderDue);

        trio.Net.Clock.Advance(TimeSpan.FromHours(4));
        Assert.True(trio.A.Find(key)!.ReminderDue);
    }

    // Job 724 AC-4: a second reopen replaces the stored reopen time, and the reminder counts from it.
    [Fact]
    public async Task Reopen_Twice_ReminderFromSecondReopen()
    {
        string key = await DecidedAsync(hours: 72);
        trio.Net.Clock.Advance(TimeSpan.FromHours(1));
        DateTimeOffset first = trio.Net.Clock.GetUtcNow();
        Assert.Null(trio.A.Reopen(key, first.AddDays(3)));
        await Network.PollAsync(trio.A, trio.B, trio.C);
        Assert.Equal(first, Stored("Alice").Reopened);
        Assert.Null(trio.B.GiveVerdict(key, "o2", null));
        await Network.PollAsync(trio.B, trio.A, trio.B, trio.C);
        Assert.Equal(RequestStatus.Decided, trio.A.Find(key)!.Status);
        Assert.Equal(first, Stored("Alice").Reopened);

        trio.Net.Clock.Advance(TimeSpan.FromDays(10));
        DateTimeOffset second = trio.Net.Clock.GetUtcNow();
        Assert.Null(trio.A.Reopen(key, second.AddHours(40)));
        await Network.PollAsync(trio.A, trio.B, trio.C);
        Assert.Equal(3, trio.A.Find(key)!.Round);
        Assert.Equal(second, Stored("Alice").Reopened);
        Assert.Null(Stored("Bob").Reopened);

        trio.Net.Clock.Advance(TimeSpan.FromHours(16));
        trio.A.CheckDeadlines();
        Assert.Null(Stored("Alice").Reminded);

        trio.Net.Clock.Advance(TimeSpan.FromHours(4));
        trio.A.CheckDeadlines();
        Assert.Equal(second.AddHours(20), Stored("Alice").Reminded);
        await Network.PollAsync(trio.A, trio.B);
        Assert.Equal(second.AddHours(20), Stored("Bob").Reminded);
    }

    // AC-13: only the asker reopens, only a decided request. Job 724 AC-3: a refused reopen leaves the stored reopen
    // time as it was; a reopen stores the clock time.
    [Fact]
    public async Task Reopen_Refusals()
    {
        string key = await DecidedAsync(hours: 72);

        Assert.Equal("Only the proposer can reopen a request.", trio.B.Reopen(key, null));
        Assert.Equal(RequestService.ReopenNotAsker, trio.C.Reopen(key, null));
        Assert.Equal("The request is not known.", trio.A.Reopen("nobody/none", null));
        Assert.Equal(
            "The deadline must be in the future.", trio.A.Reopen(key, trio.Net.Clock.GetUtcNow()));
        Assert.Null(Stored("Alice").Reopened);
        Assert.Null(Stored("Bob").Reopened);
        trio.Net.Clock.Advance(TimeSpan.FromMinutes(5));
        DateTimeOffset reopenedAt = trio.Net.Clock.GetUtcNow();
        Assert.Null(trio.A.Reopen(key, null));
        Assert.Equal(reopenedAt, Stored("Alice").Reopened);
        trio.Net.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal("Only a decided request can be reopened.", trio.A.Reopen(key, null));
        Assert.Equal(reopenedAt, Stored("Alice").Reopened);
        Assert.Equal(2, trio.A.Find(key)!.Round);
    }

    // AC-13: the asker sees Reopen on a decided request and reopens from the page; the others never see it; past
    // rounds show as "Round N: <option>, <date>".
    [Fact]
    public async Task RequestPage_Reopen_ShowsPastRound()
    {
        string key = await DecidedAsync(hours: 72);
        DateTimeOffset decidedAt = trio.Net.Clock.GetUtcNow();
        IRenderedComponent<RequestPage> bobPage = Page(trio.B, key);
        IRenderedComponent<RequestPage> carolPage = Page(trio.C, key);
        IRenderedComponent<RequestPage> cut = Page(trio.A, key);
        cut.WaitForAssertion(() => Assert.Equal("Decided: SQLite", cut.Find("span.status").TextContent), Wait.Limit);
        Assert.Empty(bobPage.FindAll("button.reopen"));
        Assert.Empty(carolPage.FindAll("button.reopen"));
        Assert.Empty(cut.FindAll("li.past-round"));
        Assert.Empty(cut.FindAll("span.round"));

        cut.Find("input.reopen-deadline").Change("2026-03-20T12:00");
        cut.Find("button.reopen").Click();

        cut.WaitForAssertion(() => Assert.Equal("Open", cut.Find("span.status").TextContent), Wait.Limit);
        Assert.Equal("Round 2", cut.Find("span.round").TextContent);
        Assert.Empty(cut.FindAll("button.reopen"));
        Assert.Empty(cut.FindAll(".reopen-error"));
        Assert.Equal(
            "Round 1: SQLite, " + TestCulture.Date(decidedAt),
            TestCulture.Plain(cut.Find("li.past-round").TextContent));
        Assert.Equal(new DateTimeOffset(2026, 3, 20, 12, 0, 0, TimeSpan.Zero), trio.A.Find(key)!.Deadline);

        await Network.PollAsync(trio.A, trio.B);
        bobPage.WaitForAssertion(() => Assert.Equal("Open", bobPage.Find("span.status").TextContent), Wait.Limit);
        Assert.StartsWith("Round 1: SQLite, ", bobPage.Find("li.past-round").TextContent, StringComparison.Ordinal);
        Assert.Equal("Round 2", bobPage.Find("span.round").TextContent);
        Assert.Empty(bobPage.FindAll("button.reopen"));
    }

    // AC-13: a bad deadline in the Reopen box is refused on the page and changes nothing.
    [Fact]
    public async Task RequestPage_Reopen_BadDeadline_Refused()
    {
        string key = await DecidedAsync(hours: 72);
        IRenderedComponent<RequestPage> cut = Page(trio.A, key);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button.reopen")), Wait.Limit);

        cut.Find("input.reopen-deadline").Change("2026-03-01T12:00");
        cut.Find("button.reopen").Click();

        cut.WaitForAssertion(
            () => Assert.Equal("The deadline must be in the future.", cut.Find(".reopen-error").TextContent),
            Wait.Limit);
        Assert.Equal("alert", cut.Find(".reopen-error").GetAttribute("role"));
        Assert.Equal(RequestStatus.Decided, trio.A.Find(key)!.Status);
    }

    // AC-14: the select lists none and the decided requests this instance asked; Send stores the reference with the
    // chosen request's current round.
    [Fact]
    public async Task AskPage_Supersedes_StoresTheRef()
    {
        string decided = await DecidedAsync(hours: 72);
        (string? open, string? error) = trio.A.Send(trio.Draft());
        Assert.Null(error);
        Assert.Null(trio.A.Reopen(decided, null));
        await Network.PollAsync(trio.A, trio.B, trio.C);
        Assert.Null(trio.B.GiveVerdict(decided, "o2", null));
        await Network.PollAsync(trio.B, trio.A);
        Assert.Equal((RequestStatus.Decided, 2), (trio.A.Find(decided)!.Status, trio.A.Find(decided)!.Round));
        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(trio.A);
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("select.supersedes option").Count), Wait.Limit);
        Assert.Equal(
            ["None", "Which database? (round 2: Postgres)"],
            cut.FindAll("select.supersedes option").Select(o => o.TextContent));
        Assert.NotNull(open);

        Fill(cut);
        cut.Find("select.supersedes").Change(cut.FindAll("select.supersedes option")[1].GetAttribute("value"));
        cut.Find("button.send").Click();

        cut.WaitForAssertion(() => Assert.Equal(3, trio.A.Sent.Count), Wait.Limit);
        Assert.Empty(cut.FindAll(".error"));
        string id = trio.A.Find(decided)!.Id;
        StoredRequest created = Assert.Single(
            new RequestStore(trio.Net.FolderOf("Alice")).Load(), stored => stored.Record.Question == "Which cache?");
        Assert.Equal(new DecisionRef(id, 2), created.Record.Supersedes);
    }

    // AC-14, job 723 AC-10: when the chosen request is reopened before Send, Send is disabled with the fixed text.
    [Fact]
    public async Task AskPage_SupersededChanged_Refused()
    {
        string decided = await DecidedAsync(hours: 72);
        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(trio.A);
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("select.supersedes option").Count), Wait.Limit);
        Assert.Equal("Which database? (round 1: SQLite)", cut.FindAll("select.supersedes option")[1].TextContent);
        Fill(cut);
        cut.Find("select.supersedes").Change(cut.FindAll("select.supersedes option")[1].GetAttribute("value"));
        Assert.Null(trio.A.Reopen(decided, null));
        int outbox = new FileOutboxStore(trio.Net.FolderOf("Alice")).Items.Count;

        cut.WaitForAssertion(
            () => Assert.Equal(RequestService.SupersededChanged, cut.Find("span.check").TextContent), Wait.Limit);
        Assert.Equal("The superseded decision has changed; choose it again.", RequestService.SupersededChanged);
        Assert.Equal("status", cut.Find("span.check").GetAttribute("role"));
        Assert.True(cut.Find("button.send").HasAttribute("disabled"));
        Assert.Single(trio.A.Sent);
        Assert.Equal(outbox, new FileOutboxStore(trio.Net.FolderOf("Alice")).Items.Count);
        Assert.Equal("Which cache?", cut.Find("input.question").GetAttribute("value"));
    }

    /// <summary>A asks B (single owner, C consulted) with a deadline in <paramref name="hours"/>; at two thirds of
    /// it A reminds B; then B chooses SQLite and A has it: the request is decided everywhere.</summary>
    private async Task<string> DecidedAsync(int hours)
    {
        ProposeDraft draft = trio.Draft();
        draft.Rule = DecisionRule.SingleOwner;
        draft.Deadline = trio.Net.Clock.GetUtcNow().AddHours(hours);
        (string? key, string? error) = trio.A.Send(draft);
        Assert.Null(error);
        await Network.PollAsync(trio.A, trio.B, trio.C);
        trio.Net.Clock.Advance(TimeSpan.FromHours(hours * 2 / 3));
        trio.A.CheckDeadlines();
        await Network.PollAsync(trio.A, trio.B);
        Assert.Null(trio.B.GiveVerdict(key!, "o1", null));
        await Network.PollAsync(trio.B, trio.A, trio.B, trio.C);
        Assert.Equal(RequestStatus.Decided, trio.A.Find(key!)!.Status);
        Assert.Equal(RequestStatus.Decided, trio.C.Find(key!)!.Status);
        return key!;
    }

    private IRenderedComponent<RequestPage> Page(VerdictApp app, string key)
    {
        return pages.Render<RequestPage>(app, p => p.Add(x => x.Key, key));
    }

    private void Fill(IRenderedComponent<ProposePage> cut)
    {
        cut.Find("input.question").Input("Which cache?");
        cut.FindAll("input.option-title")[0].Input("Redis");
        cut.FindAll("input.option-title")[1].Input("Memcached");
        cut.Find($"li.person[data-id='{trio.B.OwnId}'] input.role-decides").Change(true);
    }

    private StoredRequest Stored(string name)
    {
        return Assert.Single(new RequestStore(trio.Net.FolderOf(name)).Load());
    }
}
