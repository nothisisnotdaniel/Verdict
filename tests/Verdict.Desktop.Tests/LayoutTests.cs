using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Verdict.Core;
using Verdict.Core.Intake;

namespace Verdict.Desktop.Tests;

/// <summary>Job 723: the restyled shell and pages. The sidebar with its badges and footer (AC-1, AC-2), the status
/// pills and details lines (AC-3), option cards (AC-4, AC-5), participant chips (AC-6), the Decided banner (AC-7),
/// the Propose sections, preview and Send check (AC-8 to AC-10), card sections (AC-11), empty states (AC-12) and peer
/// text through SafeText in every new element (AC-15). Every wait is for rendered markup (Wait.Limit).</summary>
public sealed class LayoutTests : IDisposable
{
    private const string EvilName = "\u202E<b>Bob</b>";

    private readonly Trio trio = new();
    private readonly Pages pages = new();

    public void Dispose()
    {
        pages.Dispose();
        trio.Dispose();
    }

    // AC-1: brand, E2EE tag, six nav buttons with an icon each, the current one marked; badges only above 0 and
    // updated on Changed.
    [Fact]
    public async Task Sidebar_ShowsNavAndBadgesThatFollowChanges()
    {
        IRenderedComponent<App> atB = RenderApp(trio.B);
        IRenderedComponent<App> atA = RenderApp(trio.A);

        Assert.Contains("Verdict", atB.Find(".app-brand").TextContent, StringComparison.Ordinal);
        IElement tag = atB.Find(".e2ee");
        Assert.Equal("E2EE", tag.TextContent.Trim());
        Assert.Equal("End-to-end encrypted", tag.GetAttribute("title"));
        IReadOnlyList<IElement> items = atB.FindAll("nav button.nav-item");
        Assert.Equal(
            ["Inbox", "Sent", "Drafts", "Propose", "Peers", "Settings"],
            items.Select(item => item.QuerySelector(".nav-label")!.TextContent));
        Assert.All(items, item => Assert.Equal("true", item.QuerySelector("svg")!.GetAttribute("aria-hidden")));
        IElement current = Assert.Single(atB.FindAll("nav button[aria-current=page]"));
        Assert.Equal("Inbox", current.QuerySelector(".nav-label")!.TextContent);
        Assert.Equal(new Dictionary<string, string> { ["Peers"] = "2" }, Badges(atB));

        ProposeDraft draft = trio.Draft();
        draft.Rule = DecisionRule.SingleOwner;
        draft.Consulted.Clear();
        Assert.Null(trio.A.Send(draft).Error);
        atA.WaitForAssertion(
            () => Assert.Equal(new Dictionary<string, string> { ["Sent"] = "1", ["Peers"] = "2" }, Badges(atA)),
            Wait.Limit);
        await Network.PollAsync(trio.A, trio.B);
        atB.WaitForAssertion(
            () => Assert.Equal(new Dictionary<string, string> { ["Inbox"] = "1", ["Peers"] = "2" }, Badges(atB)),
            Wait.Limit);

        Assert.Null(trio.B.GiveVerdict(Trio.KeyAt(trio.B), "o1", null));
        atB.WaitForAssertion(
            () => Assert.Equal(new Dictionary<string, string> { ["Peers"] = "2" }, Badges(atB)), Wait.Limit);
        await Network.PollAsync(trio.B, trio.A);
        atA.WaitForAssertion(
            () => Assert.Equal(new Dictionary<string, string> { ["Peers"] = "2" }, Badges(atA)), Wait.Limit);
    }

    // Job 735 AC-1: clicking Propose shows the page with the heading Propose and marks it current.
    [Fact]
    public void Sidebar_ProposeOpensThePropose()
    {
        IRenderedComponent<App> cut = RenderApp(trio.A);
        IElement propose = cut.FindAll("nav button.nav-item")
            .Single(item => item.QuerySelector(".nav-label")!.TextContent == "Propose");

        propose.Click();

        cut.WaitForAssertion(() => Assert.Equal("Propose", cut.Find("h1.page-title").TextContent), Wait.Limit);
        IElement current = Assert.Single(cut.FindAll("nav button[aria-current=page]"));
        Assert.Equal("Propose", current.QuerySelector(".nav-label")!.TextContent);
        Assert.Single(cut.FindAll("aside.decider-preview"));
    }

    // AC-1: the Drafts badge counts drafts.
    [Fact]
    public void Sidebar_DraftsBadgeCountsDrafts()
    {
        using Solo solo = new();
        IRenderedComponent<App> cut = RenderApp(solo.App);
        Assert.Empty(Badges(cut));

        solo.Drop("a1.json", PushedQuestions.Write(new PushedQuestion(
            "Which database?",
            new ContextSource("Notes/Plan.md", "q-1"),
            [new PushedOption("SQLite", [], []), new PushedOption("Postgres", [], [])])));
        Assert.Equal(1, solo.App.TakeIntake());

        cut.WaitForAssertion(
            () => Assert.Equal(new Dictionary<string, string> { ["Drafts"] = "1" }, Badges(cut)), Wait.Limit);
    }

    // AC-2: the footer shows the initial and the name (full text in title) above the relay state; without a name
    // "No name set".
    [Fact]
    public void Sidebar_Footer_ShowsNameOrNoName()
    {
        IRenderedComponent<App> atA = RenderApp(trio.A);
        Assert.Equal("A", atA.Find(".sidebar-footer .avatar").TextContent);
        IElement name = atA.Find(".sidebar-footer .user-name");
        Assert.Equal("Alice", name.TextContent);
        Assert.Equal("Alice", name.GetAttribute("title"));
        Assert.Single(atA.FindAll(".sidebar-footer .user-meta .relay-status"));

        using Solo solo = new();
        IRenderedComponent<App> unnamed = RenderApp(solo.App);
        Assert.Equal("No name set", unnamed.Find(".sidebar-footer .user-name").TextContent);
        Assert.Equal("?", unnamed.Find(".sidebar-footer .avatar").TextContent);
        Assert.Equal(
            "No relay — set one in Settings",
            unnamed.Find(".sidebar-footer button.relay-status").TextContent.Trim());
    }

    // AC-3: one pill per row whose class names its kind; Inbox details asker · rule · due, Sent details rule ·
    // answered and the participant table.
    [Fact]
    public async Task Lists_ShowPillsAndDetails()
    {
        ProposeDraft draft = trio.Draft();
        draft.Deadline = Network.Start.AddDays(3);
        Assert.Null(trio.A.Send(draft).Error);
        await Network.PollAsync(trio.A, trio.B, trio.C);

        IRenderedComponent<RequestList> inboxB = pages.Render<RequestList>(trio.B, p => p.Add(x => x.Mine, false));
        IRenderedComponent<RequestList> inboxC = pages.Render<RequestList>(trio.C, p => p.Add(x => x.Mine, false));
        IRenderedComponent<RequestList> sent = pages.Render<RequestList>(trio.A, p => p.Add(x => x.Mine, true));
        AssertPill(inboxB, "status-pill status-open", "Open");
        AssertPill(inboxC, "status-pill status-waiting", "Waiting");
        AssertPill(sent, "status-pill status-open", "Open");
        Assert.Equal("Alice", inboxB.Find(".details .asker").TextContent);
        Assert.Equal("Consult, then owner", inboxB.Find(".details .rule").TextContent);
        Assert.Equal(
            "due " + TestCulture.Date(draft.Deadline.Value),
            TestCulture.Plain(inboxB.Find(".details .due").TextContent));
        Assert.Equal("0 of 1 deciders answered", sent.Find(".details .answered").TextContent);
        Assert.Empty(sent.FindAll(".details .asker"));
        Assert.Equal(2, sent.FindAll("tr.participant").Count);
        Assert.Empty(inboxB.FindAll("tr.participant"));

        string key = Trio.KeyAt(trio.B);
        Assert.Null(trio.C.Comment(key, "Fine."));
        await Network.PollAsync(trio.C, trio.A, trio.B);
        Assert.Null(trio.B.GiveVerdict(key, "o2", null));
        await Network.PollAsync(trio.B, trio.A, trio.B, trio.C);

        const string Decided = "status-pill status-decided";
        inboxB.WaitForAssertion(() => AssertPill(inboxB, Decided, "Decided: Postgres"), Wait.Limit);
        inboxC.WaitForAssertion(() => AssertPill(inboxC, Decided, "Decided: Postgres"), Wait.Limit);
        sent.WaitForAssertion(() => AssertPill(sent, Decided, "Decided: Postgres"), Wait.Limit);
        Assert.Equal("1 of 1 deciders answered", sent.Find(".details .answered").TextContent);
    }

    // AC-3: the pill rules for each kind (Shown) and their classes.
    [Fact]
    public void Pills_ClassNamesTheKind()
    {
        Assert.Equal("status-pill status-open", Shown.PillClass(PillKind.Open));
        Assert.Equal("status-pill status-waiting", Shown.PillClass(PillKind.Waiting));
        Assert.Equal("status-pill status-decided", Shown.PillClass(PillKind.Decided));
        Assert.Equal("status-pill status-undecided", Shown.PillClass(PillKind.Undecided));
        Assert.Equal("status-pill status-escalated", Shown.PillClass(PillKind.Escalated));
        Assert.Equal("status-pill status-reminder", Shown.PillClass(PillKind.Reminder));
        Assert.Equal("1 comment", Shown.Comments(1));
        Assert.Equal("2 comments", Shown.Comments(2));
        Assert.Equal("0 of 3 deciders answered", Shown.Answered(0, 3));
    }

    // AC-4: options as cards with + and − markers and the Recommended badge; choosing a card selects it and names
    // it; no select element; the verdict is sent as before.
    [Fact]
    public async Task RequestPage_OptionCards_ChooseByClicking()
    {
        ProposeDraft draft = trio.Draft();
        draft.Rule = DecisionRule.SingleOwner;
        Assert.Null(trio.A.Send(draft).Error);
        await Network.PollAsync(trio.A, trio.B);
        string key = Trio.KeyAt(trio.B);
        IRenderedComponent<RequestPage> cut = pages.Render<RequestPage>(trio.B, p => p.Add(x => x.Key, key));

        Assert.Empty(cut.FindAll("select"));
        IElement group = cut.Find("div.options[role=radiogroup]");
        IReadOnlyList<IElement> radios = group.QuerySelectorAll("input.option-radio[type=radio]").ToList();
        Assert.Equal(["Choose SQLite", "Choose Postgres"], radios.Select(radio => radio.GetAttribute("aria-label")));
        Assert.All(radios, radio => Assert.Equal("verdict-choice", radio.GetAttribute("name")));
        Assert.All(radios, radio => Assert.False(radio.HasAttribute("disabled")));
        IElement first = cut.Find(".option[data-id=o1]");
        Assert.Equal(["+", "+"], first.QuerySelectorAll(".pro .marker-pro").Select(marker => marker.TextContent));
        Assert.Equal("Pro", first.QuerySelector(".pro .marker")!.GetAttribute("aria-label"));
        Assert.Equal("−", first.QuerySelector(".con .marker")!.TextContent);
        Assert.Equal("Con", first.QuerySelector(".con .marker")!.GetAttribute("aria-label"));
        Assert.Null(first.QuerySelector(".recommended"));
        Assert.Equal("Recommended", cut.Find(".option[data-id=o2] .recommended").TextContent);
        Assert.Empty(cut.FindAll(".option.selected"));
        Assert.Empty(cut.FindAll("p.chosen"));

        cut.Find(".option[data-id=o2] input.option-radio").Change(true);

        IElement chosen = Assert.Single(cut.FindAll(".option.selected"));
        Assert.Equal("o2", chosen.GetAttribute("data-id"));
        Assert.NotNull(chosen.QuerySelector(".option-check svg"));
        Assert.Equal("Your verdict: Postgres", cut.Find("p.chosen").TextContent);
        cut.Find("button.give-verdict").Click();
        cut.WaitForAssertion(
            () => Assert.Equal(RequestService.VerdictSent, cut.Find("p.blocked span").TextContent), Wait.Limit);
        Assert.Equal("o2", trio.B.Find(key)!.OwnVerdictId);
    }

    // AC-5: while the verdict is blocked, the radios and the verdict controls are disabled with the reason.
    [Fact]
    public async Task RequestPage_Blocked_DisablesCardsAndControls()
    {
        string key = await trio.AskAsync();
        IRenderedComponent<RequestPage> cut = pages.Render<RequestPage>(trio.B, p => p.Add(x => x.Key, key));

        IReadOnlyList<IElement> radios = cut.FindAll("input.option-radio");
        Assert.Equal(2, radios.Count);
        Assert.All(radios, radio => Assert.True(radio.HasAttribute("disabled")));
        Assert.True(cut.Find("input.verdict-reason").HasAttribute("disabled"));
        Assert.True(cut.Find("button.give-verdict").HasAttribute("disabled"));
        IElement reason = cut.Find("p.blocked");
        Assert.Equal(RequestService.ConsultPending, reason.QuerySelector("span")!.TextContent);
        Assert.Equal("status", reason.GetAttribute("role"));
    }

    // AC-6: chips under "N of M deciders answered" and a native progress; the comment count only for the asker.
    [Fact]
    public async Task RequestPage_ParticipantChipsAndProgress()
    {
        string key = await trio.AskAsync();
        IRenderedComponent<RequestPage> atA = pages.Render<RequestPage>(trio.A, p => p.Add(x => x.Key, key));
        IRenderedComponent<RequestPage> atB = pages.Render<RequestPage>(trio.B, p => p.Add(x => x.Key, key));

        Assert.Equal("0 of 1 deciders answered", atA.Find("span.progress-label").TextContent);
        IElement progress = atA.Find("progress.answered-progress");
        Assert.Equal(("0", "1"), (progress.GetAttribute("value"), progress.GetAttribute("max")));
        Assert.Equal(["Bob", "Carol"], atA.FindAll("li.participant-chip .chip-name").Select(name => name.TextContent));
        Assert.Equal(["B", "C"], atA.FindAll("li.participant-chip .avatar").Select(avatar => avatar.TextContent));
        Assert.Equal(["Decider", "Consulted"], atA.FindAll(".chip-role").Select(role => role.TextContent));
        Assert.Equal(["Waiting", "0 comments"], atA.FindAll(".chip-state").Select(state => state.TextContent));
        Assert.Equal(["Waiting"], atB.FindAll(".chip-state").Select(state => state.TextContent));

        Assert.Null(trio.C.Comment(key, "Fine."));
        await Network.PollAsync(trio.C, trio.A, trio.B);
        atB.WaitForAssertion(() => Assert.False(atB.Find("button.give-verdict").HasAttribute("disabled")), Wait.Limit);
        Assert.Null(trio.B.GiveVerdict(key, "o1", null));
        await Network.PollAsync(trio.B, trio.A);

        atA.WaitForAssertion(
            () => Assert.Equal(
                ["Answered", "1 comment"], atA.FindAll(".chip-state").Select(state => state.TextContent)),
            Wait.Limit);
        Assert.Equal("1 of 1 deciders answered", atA.Find("span.progress-label").TextContent);
        Assert.Equal("1", atA.Find("progress.answered-progress").GetAttribute("value"));
    }

    // AC-7: the asker's banner names the deciders of the decided option with their quoted reason and holds Reopen;
    // a participant sees the time and no "by" part and no Reopen.
    [Fact]
    public async Task RequestPage_DecidedBanner_ByVerdict()
    {
        ProposeDraft draft = trio.Draft();
        draft.Rule = DecisionRule.SingleOwner;
        Assert.Null(trio.A.Send(draft).Error);
        await Network.PollAsync(trio.A, trio.B, trio.C);
        string key = Trio.KeyAt(trio.B);
        trio.Net.Clock.Advance(TimeSpan.FromHours(2));
        Assert.Null(trio.B.GiveVerdict(key, "o2", "We have ops.\nAnd backups."));
        await Network.PollAsync(trio.B, trio.A, trio.B, trio.C);
        IRenderedComponent<RequestPage> atA = pages.Render<RequestPage>(trio.A, p => p.Add(x => x.Key, key));
        IRenderedComponent<RequestPage> atC = pages.Render<RequestPage>(trio.C, p => p.Add(x => x.Key, key));

        IElement banner = atA.Find("section.decided-banner");
        Assert.Equal("Decided: Postgres", banner.QuerySelector("h2.decided-title span")!.TextContent);
        DateTimeOffset decidedAt = trio.A.Find(key)!.DecidedAt!.Value;
        Assert.Equal(Network.Start.AddHours(2), decidedAt);
        Assert.Equal(
            TestCulture.Date(decidedAt), TestCulture.Plain(banner.QuerySelector("time.decided-at")!.TextContent));
        Assert.Equal("Decided by Bob", banner.QuerySelector("span.decided-by")!.TextContent.Trim());
        IElement reason = Assert.Single(banner.QuerySelectorAll("li.decided-reason"));
        Assert.Equal("Bob", reason.QuerySelector(".reason-author")!.TextContent);
        Assert.Equal("We have ops.\nAnd backups.", reason.QuerySelector("q.reason-text")!.TextContent);
        Assert.NotNull(banner.QuerySelector(".reopen-section button.reopen"));

        IElement atCBanner = atC.Find("section.decided-banner");
        Assert.Equal("Decided: Postgres", atCBanner.QuerySelector("h2.decided-title span")!.TextContent);
        Assert.Equal(
            TestCulture.Date(decidedAt), TestCulture.Plain(atCBanner.QuerySelector("time.decided-at")!.TextContent));
        Assert.Null(atCBanner.QuerySelector("span.decided-by"));
        Assert.Null(atCBanner.QuerySelector(".decided-reason"));
        Assert.Empty(atC.FindAll("button.reopen"));
    }

    // AC-7: decided as asker after escalation: the asker sees its own name, a participant "the asker".
    [Fact]
    public async Task RequestPage_DecidedBanner_ByAsker()
    {
        ProposeDraft draft = trio.Draft();
        draft.Rule = DecisionRule.SingleOwner;
        draft.Deadline = Network.Start.AddHours(10);
        draft.Outcome = DeadlineOutcome.Escalate;
        (string? key, string? error) = trio.A.Send(draft);
        Assert.Null(error);
        await Network.PollAsync(trio.A, trio.B, trio.C);
        trio.Net.Clock.Advance(TimeSpan.FromHours(10));
        trio.A.CheckDeadlines();
        Assert.Null(trio.A.DecideAsAsker(key!, "o1"));
        await Network.PollAsync(trio.A, trio.B, trio.C);
        IRenderedComponent<RequestPage> atA = pages.Render<RequestPage>(trio.A, p => p.Add(x => x.Key, key!));
        IRenderedComponent<RequestPage> atB = pages.Render<RequestPage>(trio.B, p => p.Add(x => x.Key, key!));

        Assert.Equal("Decided by Alice", atA.Find("section.decided-banner span.decided-by").TextContent.Trim());
        Assert.Empty(atA.FindAll(".decided-reason"));
        atB.WaitForAssertion(
            () => Assert.Equal(
                "Decided by the proposer", atB.Find("section.decided-banner span.decided-by").TextContent),
            Wait.Limit);
    }

    // AC-8: numbered sections, a role control per person that replaces the earlier role, and the rule control with
    // its explanation; the reminder hint stays.
    [Fact]
    public void Propose_SectionsRolesAndRule()
    {
        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(trio.A);

        Assert.Equal(
            ["1 Question", "2 Options", "3 People", "4 Rules"],
            cut.FindAll("section.propose-step .propose-step-header").Select(header =>
                header.QuerySelector(".step-number")!.TextContent + " " + header.QuerySelector("h2")!.TextContent));
        Assert.Equal(
            ["Role for me", "Role for Bob", "Role for Carol"],
            cut.FindAll("li.person [role=radiogroup]").Select(group => group.GetAttribute("aria-label")));
        IElement bob = Person(cut, trio.B.OwnId);
        Assert.True(bob.QuerySelector("input.role-none")!.HasAttribute("checked"));

        Person(cut, trio.B.OwnId).QuerySelector("input.role-decides")!.Change(true);
        Assert.True(Person(cut, trio.B.OwnId).QuerySelector("input.role-decides")!.HasAttribute("checked"));
        Person(cut, trio.B.OwnId).QuerySelector("input.role-consulted")!.Change(true);
        Assert.True(Person(cut, trio.B.OwnId).QuerySelector("input.role-consulted")!.HasAttribute("checked"));
        Assert.False(Person(cut, trio.B.OwnId).QuerySelector("input.role-decides")!.HasAttribute("checked"));
        Person(cut, trio.C.OwnId).QuerySelector("input.role-decides")!.Change(true);

        Assert.Equal(
            ["Single owner", "All agree", "Majority", "Consult, then owner"],
            cut.FindAll("[role=radiogroup][aria-label='Decision rule'] .seg-item").Select(item => item.TextContent));
        Assert.Equal(Shown.RuleExplanation(DecisionRule.SingleOwner), cut.Find("span.rule-explanation").TextContent);
        cut.Find($"input.rule-option[value={nameof(DecisionRule.ConsultThenOwner)}]").Change(true);
        Assert.Equal(
            "The one decider decides once every consulted person has commented or the deadline has passed.",
            cut.Find("span.rule-explanation").TextContent);
        Assert.Single(cut.FindAll("p.deadline-hint"));

        cut.Find("input.question").Input("Which cache?");
        cut.FindAll("input.option-title")[0].Input("Redis");
        cut.FindAll("input.option-title")[1].Input("Memcached");
        Assert.False(cut.Find("button.send").HasAttribute("disabled"));
        cut.Find("button.send").Click();

        cut.WaitForAssertion(() => Assert.Single(trio.A.Sent), Wait.Limit);
        Assert.Empty(cut.FindAll(".error"));
        RequestView view = Assert.Single(trio.A.Sent);
        Assert.Equal(DecisionRule.ConsultThenOwner, view.Rule);
        Assert.Equal(
            [(trio.B.OwnId, "Consulted"), (trio.C.OwnId, "Decider")],
            view.Participants.Select(person => (person.Id, person.Role)).OrderBy(pair => pair.Item2));
    }

    // AC-9: the decider preview follows the fields.
    [Fact]
    public void Propose_DeciderPreview_FollowsTheFields()
    {
        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(trio.A);
        IElement preview = cut.Find("aside.decider-preview");
        Assert.Equal("Decider preview", preview.QuerySelector(".preview-eyebrow span")!.TextContent);
        Assert.Equal("Proposed by Alice · Single owner", cut.Find(".preview-meta").TextContent);

        cut.Find("input.question").Input("Which cache?");
        cut.FindAll("input.option-title")[0].Input("Redis");
        cut.FindAll("textarea.option-pros")[0].Input("fast\n\nknown");
        cut.FindAll("textarea.option-cons")[0].Input("memory");
        cut.FindAll("input.recommend")[0].Change(true);
        cut.Find($"input.rule-option[value={nameof(DecisionRule.Majority)}]").Change(true);

        Assert.Equal("Which cache?", cut.Find(".preview-question").TextContent);
        Assert.Equal("Proposed by Alice · Majority", cut.Find(".preview-meta").TextContent);
        IReadOnlyList<IElement> options = cut.FindAll(".preview-option");
        Assert.Equal(2, options.Count);
        Assert.Equal("Redis", options[0].QuerySelector(".preview-title")!.TextContent);
        Assert.Equal(["+ fast, known"], options[0].QuerySelectorAll(".preview-pro").Select(line => line.TextContent));
        Assert.Equal(["− memory"], options[0].QuerySelectorAll(".preview-con").Select(line => line.TextContent));
        Assert.Equal("Recommended", options[0].QuerySelector(".recommended")!.TextContent);
        Assert.Null(options[1].QuerySelector(".recommended"));

        cut.Find("input.question").Input("\u202E<b>Which</b>");
        Assert.Equal(SafeText.Clean("\u202E<b>Which</b>"), cut.Find(".preview-question").TextContent);
        Assert.Empty(cut.FindAll("aside b"));
        Assert.DoesNotContain('\u202E', cut.Find("aside.decider-preview").OuterHtml);
    }

    // Job 760, AC-1 and AC-2: the pros are one line and the cons are one line, the pro line first.
    [Fact]
    public void Propose_Preview_JoinsProsAndConsOnOneLineEach()
    {
        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(trio.A);

        cut.FindAll("textarea.option-pros")[0].Input("fast\nknown");
        cut.FindAll("textarea.option-cons")[0].Input("memory\ncost");

        IElement item = cut.FindAll(".preview-option-item")[0];
        IElement pro = Assert.Single(item.QuerySelectorAll(".preview-pro"));
        IElement con = Assert.Single(item.QuerySelectorAll(".preview-con"));
        Assert.Equal("+ fast, known", pro.TextContent);
        Assert.Equal("\u2212 memory, cost", con.TextContent);
        Assert.Equal(
            ["preview-pro", "preview-con"],
            item.QuerySelectorAll(".preview-pro-con").Select(line => line.ClassList[0]));
        // AC-8: both carry the existing wrap-text class, so a long line wraps.
        Assert.Contains("wrap-text", pro.ClassList);
        Assert.Contains("wrap-text", con.ClassList);
    }

    // Job 760, AC-3: blank lines are left out, entries are trimmed, and a kind without an entry has no line.
    [Fact]
    public void Propose_Preview_SkipsBlankLinesAndEmptyKinds()
    {
        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(trio.A);

        cut.FindAll("textarea.option-pros")[0].Input("fast\n\n  known  ");
        cut.FindAll("textarea.option-cons")[0].Input("  \n\t\n");
        cut.FindAll("textarea.option-cons")[1].Input("\n  cost \n ");

        IReadOnlyList<IElement> items = cut.FindAll(".preview-option-item");
        Assert.Equal("+ fast, known", Assert.Single(items[0].QuerySelectorAll(".preview-pro")).TextContent);
        Assert.Empty(items[0].QuerySelectorAll(".preview-con"));
        Assert.Empty(items[1].QuerySelectorAll(".preview-pro"));
        Assert.Equal("\u2212 cost", Assert.Single(items[1].QuerySelectorAll(".preview-con")).TextContent);
    }

    // Job 760, AC-4: each entry passes SafeText.OneLine; markup shows as literal text.
    [Fact]
    public void Propose_Preview_CleansEachProAndCon()
    {
        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(trio.A);

        cut.FindAll("textarea.option-pros")[0].Input("\u202Efast\n<b>x</b>");
        cut.FindAll("textarea.option-cons")[0].Input("slow\u202E");

        IElement item = cut.FindAll(".preview-option-item")[0];
        Assert.Equal(
            "+ " + SafeText.Placeholder + "fast, <b>x</b>", item.QuerySelector(".preview-pro")!.TextContent);
        Assert.Equal("\u2212 slow" + SafeText.Placeholder, item.QuerySelector(".preview-con")!.TextContent);
        Assert.Empty(cut.FindAll("aside b"));
        Assert.DoesNotContain('\u202E', cut.Find("aside.decider-preview").OuterHtml);
    }

    // Job 760, AC-6: the aside ends with one helper note after the preview surface, also for an empty draft.
    [Fact]
    public void Propose_Preview_HasTheHelperNoteAfterTheSurface()
    {
        const string Note =
            "Deciders get this request end-to-end encrypted and can comment before recording a verdict.";
        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(trio.A);

        AssertNote(cut, Note);

        cut.Find("input.question").Input("Which cache?");
        cut.FindAll("textarea.option-pros")[0].Input("fast");

        AssertNote(cut, Note);
    }

    // Job 760, AC-8: app.css sizes the note with one declaration and leaves the pro and con rule as it was.
    [Fact]
    public void AppCss_PreviewNote_IsElevenPixels()
    {
        string css = File.ReadAllText(
            Path.Combine(LocalisationTests.RepoRoot(), "src", "Verdict.Desktop", "wwwroot", "app.css"))
            .ReplaceLineEndings("\n");

        Assert.Contains("\n.preview-note {\n  font-size: 11px;\n}\n", css, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(css, @"\.preview-note\b"));
        Assert.Contains(
            "\n.preview-pro-con {\n  font-size: 11px;\n  color: var(--text-secondary);\n  line-height: 1.35;\n}\n",
            css,
            StringComparison.Ordinal);
        Assert.Single(Regex.Matches(css, @"\.preview-pro-con\b"));
    }

    // AC-10: a refusal from Send itself (too large) shows with role=alert and keeps the form.
    [Fact]
    public void Propose_SendRefused_ShowsAlertKeepsForm()
    {
        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(trio.A);
        cut.Find("input.question").Input("Which database?");
        cut.Find("textarea.context").Input(new string('x', 20_000));
        cut.FindAll("input.option-title")[0].Input("SQLite");
        cut.FindAll("textarea.option-pros")[0].Input(string.Join('\n', Enumerable.Repeat(new string('p', 900), 30)));
        cut.FindAll("input.option-title")[1].Input("Postgres");
        cut.FindAll("textarea.option-pros")[1].Input(string.Join('\n', Enumerable.Repeat(new string('q', 900), 30)));
        Person(cut, trio.B.OwnId).QuerySelector("input.role-decides")!.Change(true);
        Assert.Empty(cut.FindAll("span.check"));
        Assert.False(cut.Find("button.send").HasAttribute("disabled"));

        cut.Find("button.send").Click();

        cut.WaitForAssertion(() => Assert.Equal(RequestService.TooLarge, cut.Find("p.error").TextContent), Wait.Limit);
        IElement error = cut.Find("p.error");
        Assert.Equal("alert", error.GetAttribute("role"));
        Assert.Equal("Which database?", cut.Find("input.question").GetAttribute("value"));
        Assert.Empty(trio.A.Sent);
    }

    // AC-10: CheckDraft writes no file and enqueues nothing, for a valid and for a refused draft.
    [Fact]
    public void CheckDraft_WritesNothing()
    {
        string folder = trio.Net.FolderOf("Alice");
        Dictionary<string, byte[]> before = Snapshot(folder);
        ProposeDraft valid = trio.Draft();
        ProposeDraft refused = trio.Draft();
        refused.Deciders.Clear();

        Assert.Null(trio.A.CheckDraft(valid));
        Assert.False(string.IsNullOrEmpty(trio.A.CheckDraft(refused)));

        Dictionary<string, byte[]> after = Snapshot(folder);
        Assert.Equal(before.Keys.Order(StringComparer.Ordinal), after.Keys.Order(StringComparer.Ordinal));
        Assert.All(before, file => Assert.Equal(file.Value, after[file.Key]));
        Assert.Empty(trio.A.Sent);
        Assert.Equal(0, trio.A.Undelivered);
    }

    // AC-11: Peers and Settings in card sections with an h2 each.
    [Fact]
    public void PeersAndSettings_CardSections()
    {
        IRenderedComponent<PeersPage> peers = pages.Render<PeersPage>(trio.A);
        IRenderedComponent<SettingsPage> settings = pages.Render<SettingsPage>(trio.A);

        Assert.Equal(
            ["Your card", "Add a peer", "Your peers"],
            peers.FindAll("section.card-section").Select(section => section.QuerySelector("h2")!.TextContent));
        Assert.Equal(2, peers.FindAll("section.peer-list-section li.peer").Count);
        Assert.Equal(
            ["profile", "refused", "intake-refused", "repeated-verdicts", "updates", "appearance", "language"],
            settings.FindAll("section").Select(section => section.ClassList[0]));
        Assert.Equal("Profile", settings.Find("section.profile").GetAttribute("aria-label"));
        Assert.Equal(
            ["Refused messages", "Refused pushed questions", "Repeated verdicts", "Updates", "Appearance", "Language"],
            settings.FindAll("section > h2").Select(heading => heading.TextContent));
        Assert.NotNull(settings.Find("section.relay-settings").QuerySelector(".relay-inline-status"));
    }

    // AC-12: empty Inbox (with the no-relay hint), Sent, Drafts and peer list show an empty state.
    [Fact]
    public void EmptyStates()
    {
        using Solo solo = new();
        IRenderedComponent<RequestList> inbox = pages.Render<RequestList>(solo.App, p => p.Add(x => x.Mine, false));
        IRenderedComponent<RequestList> sent = pages.Render<RequestList>(solo.App, p => p.Add(x => x.Mine, true));
        IRenderedComponent<DraftsPage> drafts = pages.Render<DraftsPage>(solo.App);
        IRenderedComponent<PeersPage> peers = pages.Render<PeersPage>(solo.App);

        foreach (IElement state in new[]
        {
            inbox.Find(".empty-state"), sent.Find(".empty-state"), drafts.Find(".empty-state"),
            peers.Find("section.peer-list-section .empty-state"),
        })
        {
            Assert.NotNull(state.QuerySelector(".empty-state-icon svg[aria-hidden=true]"));
            Assert.False(string.IsNullOrWhiteSpace(state.QuerySelector("p.empty")!.TextContent));
        }

        Assert.Equal("No requests yet. You are all caught up.", inbox.Find(".empty-state p.empty").TextContent);
        Assert.NotNull(inbox.Find(".empty-state").QuerySelector("p.hint.no-relay"));
        Assert.Equal("You have not proposed anything yet.", sent.Find(".empty-state p.empty").TextContent);
    }

    // Job 735 AC-7: the Propose page, the Sent list (empty and with rows) and the Request page at proposer and
    // decider (open, escalated, decided by verdict, decided by the proposer) never say ask, asks, asked or asker.
    [Fact]
    public async Task ShownTexts_NeverSayAsk()
    {
        IRenderedComponent<ProposePage> propose = pages.Render<ProposePage>(trio.A);
        IRenderedComponent<RequestList> sent = pages.Render<RequestList>(trio.A, p => p.Add(x => x.Mine, true));
        sent.WaitForAssertion(() => Assert.Single(sent.FindAll(".empty-state")), Wait.Limit);
        AssertNoAsk(propose);
        AssertNoAsk(sent);

        ProposeDraft escalating = trio.Draft();
        escalating.Rule = DecisionRule.SingleOwner;
        escalating.Deadline = Network.Start.AddHours(10);
        escalating.Outcome = DeadlineOutcome.Escalate;
        (string? escalatedKey, string? error) = trio.A.Send(escalating);
        Assert.Null(error);
        await Network.PollAsync(trio.A, trio.B, trio.C);
        AssertRequestPages(escalatedKey!, "Open", "span.status");

        trio.Net.Clock.Advance(TimeSpan.FromHours(10));
        trio.A.CheckDeadlines();
        await Network.PollAsync(trio.A, trio.B, trio.C);
        AssertRequestPages(escalatedKey!, "The deadline passed;", "p.escalated");

        Assert.Null(trio.A.DecideAsAsker(escalatedKey!, "o1"));
        await Network.PollAsync(trio.A, trio.B, trio.C);
        AssertRequestPages(escalatedKey!, "Decided by", "section.decided-banner span.decided-by");

        ProposeDraft single = trio.Draft();
        single.Question = "Which cache?";
        single.Rule = DecisionRule.SingleOwner;
        (string? verdictKey, string? sendError) = trio.A.Send(single);
        Assert.Null(sendError);
        await Network.PollAsync(trio.A, trio.B, trio.C);
        Assert.Null(trio.B.GiveVerdict(verdictKey!, "o2", "We have ops."));
        await Network.PollAsync(trio.B, trio.A, trio.B, trio.C);
        AssertRequestPages(verdictKey!, "Decided: Postgres", "section.decided-banner h2.decided-title");

        sent.WaitForAssertion(
            () => Assert.Equal(2, sent.FindAll(".sent-item-title-group span.status-pill").Count), Wait.Limit);
        AssertNoAsk(sent);
    }

    // AC-15: a peer name with a bidi override and markup renders as cleaned literal text in the chips, the banner,
    // the option cards, the preview and the footer.
    [Fact]
    public async Task PeerText_CleanedInNewElements()
    {
        using Network net = new();
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(bob.SaveSettings(EvilName, net.RelayUrl.AbsoluteUri));
        Network.Introduce(alice, bob);
        ProposeDraft draft = new() { Question = "Which?", Rule = DecisionRule.SingleOwner };
        draft.Options[0].Title = "\u202E<i>One</i>";
        draft.Options[0].Pros = "<u>pro</u>";
        draft.Options[1].Title = "Two";
        draft.Deciders.Add(bob.OwnId);
        (string? key, string? error) = alice.Send(draft);
        Assert.Null(error);
        await Network.PollAsync(alice, bob);
        Assert.Null(bob.GiveVerdict(Trio.KeyAt(bob), "o1", "\u202E<b>because</b>"));
        await Network.PollAsync(bob, alice);

        IRenderedComponent<RequestPage> page = pages.Render<RequestPage>(alice, p => p.Add(x => x.Key, key!));
        IRenderedComponent<App> footer = RenderApp(bob);
        IRenderedComponent<ProposePage> ask = pages.Render<ProposePage>(alice);
        string shown = SafeText.OneLine(EvilName);

        Assert.Equal(shown, page.Find("li.participant-chip .chip-name").TextContent);
        Assert.Equal(shown, page.Find(".decided-by .decider-name").TextContent);
        Assert.Equal(shown, page.Find(".decided-reason .reason-author").TextContent);
        Assert.Equal(SafeText.Clean("\u202E<b>because</b>"), page.Find("q.reason-text").TextContent);
        Assert.Equal(
            "Decided: " + SafeText.OneLine("\u202E<i>One</i>"), page.Find("h2.decided-title span").TextContent);
        Assert.Equal(SafeText.Clean("\u202E<i>One</i>"), page.Find(".option[data-id=o1] h2.title").TextContent);
        Assert.Equal("<u>pro</u>", page.Find(".option[data-id=o1] .pro .text").TextContent);
        Assert.Equal(shown, footer.Find(".sidebar-footer .user-name").TextContent);
        Assert.Equal(shown, footer.Find(".sidebar-footer .user-name").GetAttribute("title"));
        Assert.Equal(shown, Person(ask, bob.OwnId).QuerySelector(".person-name")!.TextContent);

        Assert.Empty(page.FindAll("b"));
        Assert.Empty(page.FindAll("i"));
        Assert.Empty(page.FindAll("u"));
        Assert.Empty(footer.FindAll(".sidebar b"));
        Assert.Empty(ask.FindAll("b"));
        Assert.DoesNotContain('\u202E', page.Markup);
        Assert.DoesNotContain('\u202E', footer.Markup);
        Assert.DoesNotContain('\u202E', Person(ask, bob.OwnId).OuterHtml);
    }

    private static void AssertPill<T>(IRenderedComponent<T> cut, string css, string text)
        where T : Microsoft.AspNetCore.Components.IComponent
    {
        IElement row = Assert.Single(cut.FindAll(".request"));
        IElement pill = Assert.Single(row.QuerySelectorAll(".status-pill"), pill => pill.Closest("table") is null);
        Assert.Equal(css, pill.ClassName);
        Assert.Equal(text, pill.TextContent);
    }

    private static Dictionary<string, string> Badges(IRenderedComponent<App> cut)
    {
        return cut.FindAll("nav button.nav-item")
            .Where(item => item.QuerySelector(".nav-badge") is not null)
            .ToDictionary(
                item => item.QuerySelector(".nav-label")!.TextContent,
                item => item.QuerySelector(".nav-badge")!.TextContent,
                StringComparer.Ordinal);
    }

    /// <summary>Renders the request at the proposer (A) and the decider (B), waits until each shows
    /// <paramref name="expected"/> at <paramref name="css"/>, then checks the whole page text.</summary>
    private void AssertRequestPages(string key, string expected, string css)
    {
        foreach (VerdictApp app in new[] { trio.A, trio.B })
        {
            IRenderedComponent<RequestPage> page = pages.Render<RequestPage>(app, p => p.Add(x => x.Key, key));
            page.WaitForAssertion(
                () => Assert.StartsWith(expected, page.Find(css).TextContent.Trim(), StringComparison.Ordinal),
                Wait.Limit);
            AssertNoAsk(page);
        }
    }

    private static void AssertNoAsk<T>(IRenderedComponent<T> cut)
        where T : Microsoft.AspNetCore.Components.IComponent
    {
        string shown = string.Concat(cut.Nodes.Select(node => node.TextContent));
        Assert.False(string.IsNullOrWhiteSpace(shown));
        Assert.DoesNotMatch(new Regex(@"\b(ask|asks|asked|asker)\b", RegexOptions.IgnoreCase), shown);
    }

    private static void AssertNote(IRenderedComponent<ProposePage> cut, string text)
    {
        IElement aside = cut.Find("aside.decider-preview");
        IElement note = Assert.Single(aside.QuerySelectorAll("p.helper-note.preview-note"));
        Assert.Equal(text, note.TextContent);
        Assert.Contains("decider-preview", note.ParentElement!.ClassList);
        Assert.Contains("preview-surface", note.PreviousElementSibling!.ClassList);
        Assert.Null(note.NextElementSibling);
        Assert.Single(cut.FindAll(".preview-note"));
    }

    private static IElement Person(IRenderedComponent<ProposePage> cut, string id)
    {
        return cut.FindAll("li.person").Single(row => row.GetAttribute("data-id") == id);
    }

    private static Dictionary<string, byte[]> Snapshot(string folder)
    {
        return Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .ToDictionary(
                file => Path.GetRelativePath(folder, file),
                file => File.ReadAllBytes(file),
                StringComparer.Ordinal);
    }

    private IRenderedComponent<App> RenderApp(VerdictApp app)
    {
        BunitContext context = pages.For(app);
        context.Services.AddSingleton(new StartResult(app, null));
        return context.Render<App>();
    }
}
