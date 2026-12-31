using System.Buffers.Text;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Core.Messages;
using Verdict.Core.Relay;
using Verdict.Core.Tests.Identity;
using Verdict.Identity;
using Verdict.Tests.Shared;

namespace Verdict.Desktop.Tests;

/// <summary>Job 708: the asker's reminders (AC-5), the reminders a participant takes (AC-6), the reminder note
/// (AC-7), the deadline outcomes undecided (AC-8) and escalated (AC-9), a due deadline applied before a late comment
/// or verdict (AC-10), the deadline loop (AC-11) and <c>requests.json</c> version 1 (AC-12).</summary>
public sealed class DeadlineReminderTests : IDisposable
{
    private static readonly DateTimeOffset Start = Network.Start;

    private readonly Network net = new();
    private readonly Pages pages = new();
    private readonly VerdictApp a;
    private readonly VerdictApp b;
    private readonly VerdictApp c;
    private readonly VerdictApp d;

    public DeadlineReminderTests()
    {
        a = net.Open("Alice", 1);
        b = net.Open("Bob", 2);
        c = net.Open("Carol", 3);
        d = net.Open("Dave", 4);
        Network.Introduce(a, b, c, d);
    }

    public void Dispose()
    {
        pages.Dispose();
        net.Dispose();
    }

    // AC-5: from the reminder time on (and not before) one reminder goes to each decider without a verdict who is
    // not the asker; deciders who answered and consulted people get none; later checks send nothing.
    [Fact]
    public async Task Reminder_SentOnceToUnansweredDeciders()
    {
        string key = await AskAsync(Draft([b, c], [d], DecisionRule.AllAgree, 72, DeadlineOutcome.CloseUndecided));
        Assert.Null(c.GiveVerdict(key, "o1", null));
        await Network.PollAsync(c, a);
        List<string> before = OutboxIds("Alice");

        net.Clock.Advance(TimeSpan.FromHours(48) - TimeSpan.FromMinutes(1));
        a.CheckDeadlines();
        Assert.Equal(before, OutboxIds("Alice"));
        Assert.Null(StoredAt("Alice").Reminded);

        net.Clock.Advance(TimeSpan.FromMinutes(1));
        a.CheckDeadlines();
        OutboxItem reminder = Assert.Single(new FileOutboxStore(net.FolderOf("Alice")).Items,
            item => !before.Contains(item.Id));
        Assert.Equal(b.OwnId, Base64Url.EncodeToString(reminder.RecipientKey));
        Assert.Equal(Start.AddHours(48), StoredAt("Alice").Reminded);

        a.CheckDeadlines();
        net.Clock.Advance(TimeSpan.FromHours(1));
        a.CheckDeadlines();
        Assert.Equal(before.Count + 1, OutboxIds("Alice").Count);
        Assert.Equal(1, a.Find(key)!.Revision);

        await Network.PollAsync(a, b, c, d);
        Assert.True(b.Find(key)!.ReminderDue);
        Assert.Equal(Start.AddHours(49), StoredAt("Bob").Reminded);
        Assert.Null(StoredAt("Carol").Reminded);
        Assert.Null(StoredAt("Dave").Reminded);
        Assert.Equal(0, b.RefusedCount + c.RefusedCount + d.RefusedCount);
    }

    // AC-5: a decided request gets no reminder, and one whose first check is at or after the deadline gets only the
    // outcome (its update), no reminder.
    [Fact]
    public async Task Reminder_NoneForDecidedOrLateFirstCheck()
    {
        string decided = await AskAsync(Draft([b], [], DecisionRule.SingleOwner, 72, DeadlineOutcome.CloseUndecided));
        string late = await AskAsync(Draft([b], [], DecisionRule.SingleOwner, 10, DeadlineOutcome.CloseUndecided));
        Assert.Null(b.GiveVerdict(decided, "o1", null));
        await Network.PollAsync(b, a, b);
        Assert.Equal(RequestStatus.Decided, a.Find(decided)!.Status);
        List<string> before = OutboxIds("Alice");

        net.Clock.Advance(TimeSpan.FromHours(48));
        a.CheckDeadlines();

        Assert.Equal(before.Count + 1, OutboxIds("Alice").Count);
        Assert.Equal(RequestStatus.Undecided, a.Find(late)!.Status);
        Assert.All(new RequestStore(net.FolderOf("Alice")).Load(), stored => Assert.Null(stored.Reminded));
        await Network.PollAsync(a, b);
        Assert.Equal(0, b.RefusedCount);
        Assert.Equal(RequestStatus.Undecided, b.Find(late)!.Status);
        Assert.All(new RequestStore(net.FolderOf("Bob")).Load(), stored => Assert.Null(stored.Reminded));
    }

    // AC-5: a withdrawn request gets no reminder.
    [Fact]
    public async Task Reminder_NoneForWithdrawn()
    {
        await AskAsync(Draft([b], [], DecisionRule.SingleOwner, 72, DeadlineOutcome.CloseUndecided));
        RequestStore store = new(net.FolderOf("Alice"));
        StoredRequest stored = Assert.Single(store.Load());
        DecisionRequest withdrawn = DecisionRequest.FromRecord(stored.Record, net.Clock);
        withdrawn.Withdraw();
        store.Save([Copy(stored, withdrawn.ToRecord(), stored.Reminded)]);
        VerdictApp reopened = net.Open("Alice", 11);
        List<string> before = OutboxIds("Alice");

        net.Clock.Advance(TimeSpan.FromHours(48));
        reopened.CheckDeadlines();

        Assert.Equal(before, OutboxIds("Alice"));
        Assert.Null(StoredAt("Alice").Reminded);
    }

    // AC-6: a reminder from the asker to a decider of an open request is taken once and sets only Reminded.
    [Fact]
    public async Task Reminder_FromAsker_TakenOnceChangesOnlyReminded()
    {
        string key = await AskAsync(Draft([b], [c], DecisionRule.SingleOwner, 72, DeadlineOutcome.CloseUndecided));
        StoredRequest before = StoredAt("Bob");
        string id = before.Record.Id;
        net.Clock.Advance(TimeSpan.FromHours(1));
        await SealAndPostAsync(Keys("Alice"), Keys("Bob"), ReminderMessages.Payload(id));

        await b.PollOnceAsync(CancellationToken.None);

        StoredRequest after = StoredAt("Bob");
        Assert.Equal(0, b.RefusedCount);
        Assert.Equal(Start.AddHours(1), after.Reminded);
        Assert.Equal(RequestRecords.ToBytes(before.Record), RequestRecords.ToBytes(after.Record));
        Assert.Equal((before.At, before.Revision, before.OwnVerdict), (after.At, after.Revision, after.OwnVerdict));
        Assert.Equal(before.Answered, after.Answered);
        Assert.Equal(0, b.Undelivered);
        Assert.True(b.Find(key)!.ReminderDue);

        await SealAndPostAsync(Keys("Alice"), Keys("Bob"), ReminderMessages.Payload(id));
        await ExpectDroppedAsync(b, "Bob", RequestService.ReminderTaken, key);
    }

    public static TheoryData<string> Forged => new() { "unknown request", "other sender", "consulted", "closed" };

    // AC-6: every other reminder is dropped with a fixed reason and changes nothing.
    [Theory]
    [MemberData(nameof(Forged))]
    public async Task Reminder_Forged_Dropped(string what)
    {
        string key = await AskAsync(Draft([b], [c], DecisionRule.SingleOwner, 72, DeadlineOutcome.CloseUndecided));
        string id = StoredAt("Bob").Record.Id;
        if (what == "closed")
        {
            Assert.Null(b.GiveVerdict(key, "o1", null));
            await Network.PollAsync(b, a, b);
            Assert.Equal(RequestStatus.Decided, b.Find(key)!.Status);
        }

        (string from, string to, string requestId, string reason) = what switch
        {
            "unknown request" => ("Alice", "Bob", "nope", RequestService.ReminderUnknown),
            "other sender" => ("Carol", "Bob", id, RequestService.ReminderUnknown),
            "consulted" => ("Alice", "Carol", id, RequestService.ReminderNotDecider),
            _ => ("Alice", "Bob", id, RequestService.ReminderNotOpen),
        };
        await SealAndPostAsync(Keys(from), Keys(to), ReminderMessages.Payload(requestId));

        await ExpectDroppedAsync(to == "Bob" ? b : c, to, reason, key);
        Assert.Null(StoredAt(to).Reminded);
    }

    // Job 722 AC-1, AC-2: a reminder that reaches a decider after its own verdict, on a request still open, is
    // dropped with a fixed reason and stores nothing; no "Reminder" shows in the Inbox row or on the Request page.
    [Fact]
    public async Task Reminder_AfterOwnVerdict_Dropped()
    {
        string key = await AskAsync(Draft([b, c], [], DecisionRule.AllAgree, 72, DeadlineOutcome.CloseUndecided));
        string id = StoredAt("Bob").Record.Id;
        Assert.Null(b.GiveVerdict(key, "o1", null));
        await Network.PollAsync(b, a, b);
        Assert.Equal(RequestStatus.Open, b.Find(key)!.Status);
        Assert.NotNull(StoredAt("Bob").OwnVerdict);
        net.Clock.Advance(TimeSpan.FromHours(1));

        await SealAndPostAsync(Keys("Alice"), Keys("Bob"), ReminderMessages.Payload(id));
        await ExpectDroppedAsync(b, "Bob", RequestService.ReminderAfterVerdict, key);

        Assert.Null(StoredAt("Bob").Reminded);
        Assert.False(b.Find(key)!.ReminderDue);
        Assert.False(Assert.Single(b.Inbox, view => view.Key == key).ReminderDue);
        IRenderedComponent<RequestPage> atB = pages.Render<RequestPage>(b, p => p.Add(x => x.Key, key));
        IRenderedComponent<RequestList> inboxB = pages.Render<RequestList>(b, p => p.Add(x => x.Mine, false));
        atB.WaitForAssertion(() => Assert.Equal("Open", atB.Find("span.status").TextContent), Wait.Limit);
        inboxB.WaitForAssertion(() => Assert.Single(inboxB.FindAll("span.status-pill")), Wait.Limit);
        Assert.Empty(atB.FindAll("p.reminder"));
        Assert.Empty(inboxB.FindAll("span.status-reminder"));
    }

    // Job 722 AC-4: a reminder taken before the verdict stays stored after it; the next one is dropped because of
    // the verdict (that check comes before "already taken").
    [Fact]
    public async Task Reminder_TakenBeforeVerdict_KeptThenNextDropped()
    {
        string key = await AskAsync(Draft([b, c], [], DecisionRule.AllAgree, 72, DeadlineOutcome.CloseUndecided));
        string id = StoredAt("Bob").Record.Id;
        net.Clock.Advance(TimeSpan.FromHours(1));
        await SealAndPostAsync(Keys("Alice"), Keys("Bob"), ReminderMessages.Payload(id));
        await b.PollOnceAsync(CancellationToken.None);
        Assert.Equal(0, b.RefusedCount);
        Assert.Equal(Start.AddHours(1), StoredAt("Bob").Reminded);

        Assert.Null(b.GiveVerdict(key, "o1", null));
        await Network.PollAsync(b, a, b);
        Assert.Equal(RequestStatus.Open, b.Find(key)!.Status);
        Assert.Equal(Start.AddHours(1), StoredAt("Bob").Reminded);

        net.Clock.Advance(TimeSpan.FromHours(1));
        await SealAndPostAsync(Keys("Alice"), Keys("Bob"), ReminderMessages.Payload(id));
        await ExpectDroppedAsync(b, "Bob", RequestService.ReminderAfterVerdict, key);
        Assert.Equal(Start.AddHours(1), StoredAt("Bob").Reminded);
    }

    // AC-7: a decider holding a reminder sees the note on the Request page and "Reminder" in its Inbox row until it
    // sends a verdict or the request is no longer open.
    [Fact]
    public async Task ReminderNote_UntilVerdictOrClosed()
    {
        string key = await AskAsync(Draft([b, c], [], DecisionRule.AllAgree, 72, DeadlineOutcome.CloseUndecided));
        IRenderedComponent<RequestPage> atB = pages.Render<RequestPage>(b, p => p.Add(x => x.Key, key));
        IRenderedComponent<RequestPage> atC = pages.Render<RequestPage>(c, p => p.Add(x => x.Key, key));
        IRenderedComponent<RequestList> inboxB = pages.Render<RequestList>(b, p => p.Add(x => x.Mine, false));
        IRenderedComponent<RequestList> inboxC = pages.Render<RequestList>(c, p => p.Add(x => x.Mine, false));
        Assert.Empty(atB.FindAll("p.reminder"));
        Assert.Empty(inboxB.FindAll("span.status-reminder"));

        net.Clock.Advance(TimeSpan.FromHours(48));
        a.CheckDeadlines();
        await Network.PollAsync(a, b, c);

        foreach (IRenderedComponent<RequestPage> cut in new[] { atB, atC })
        {
            cut.WaitForAssertion(
                () => Assert.Equal(
                    "Reminder: your verdict is due by 3/5/2026 9:00 AM.",
                    TestCulture.Plain(cut.Find("p.reminder").TextContent)),
                Wait.Limit);
            Assert.Equal("status", cut.Find("p.reminder").GetAttribute("role"));
        }

        inboxB.WaitForAssertion(
            () => Assert.Equal("Reminder", inboxB.Find("span.status-reminder").TextContent), Wait.Limit);
        inboxC.WaitForAssertion(
            () => Assert.Equal("Reminder", inboxC.Find("span.status-reminder").TextContent), Wait.Limit);

        atB.Find(".option[data-id=o1] input.option-radio").Change(true);
        atB.Find("button.give-verdict").Click();
        atB.WaitForAssertion(() => Assert.Empty(atB.FindAll("p.reminder")), Wait.Limit);
        inboxB.WaitForAssertion(() => Assert.Empty(inboxB.FindAll("span.status-reminder")), Wait.Limit);

        net.Clock.Advance(TimeSpan.FromHours(24));
        a.CheckDeadlines();
        await Network.PollAsync(a, c);
        atC.WaitForAssertion(() => Assert.Equal("Undecided", atC.Find("span.status").TextContent), Wait.Limit);
        Assert.Empty(atC.FindAll("p.reminder"));
        inboxC.WaitForAssertion(() => Assert.Empty(inboxC.FindAll("span.status-reminder")), Wait.Limit);
    }

    // AC-7: the asker who is itself an unanswered decider sees the note from the reminder time on, until its verdict.
    [Fact]
    public async Task ReminderNote_AskerAsDecider_FromReminderTime()
    {
        string key = await AskAsync(Draft([a, b], [], DecisionRule.AllAgree, 72, DeadlineOutcome.CloseUndecided));
        net.Clock.Advance(TimeSpan.FromHours(48) - TimeSpan.FromMinutes(1));
        IRenderedComponent<RequestPage> early = pages.Render<RequestPage>(a, p => p.Add(x => x.Key, key));
        Assert.Empty(early.FindAll("p.reminder"));

        net.Clock.Advance(TimeSpan.FromMinutes(1));
        IRenderedComponent<RequestPage> atA = pages.Render<RequestPage>(a, p => p.Add(x => x.Key, key));
        Assert.Equal(
            "Reminder: your verdict is due by 3/5/2026 9:00 AM.", TestCulture.Plain(atA.Find("p.reminder").TextContent));

        Assert.Null(a.GiveVerdict(key, "o2", null));
        atA.WaitForAssertion(() => Assert.Empty(atA.FindAll("p.reminder")), Wait.Limit);
    }

    // AC-8: at a CloseUndecided deadline the asker's request becomes Undecided with an update to every participant;
    // their Inbox and Request page show "Undecided".
    [Fact]
    public async Task CloseUndecided_AtDeadline_EveryoneSeesUndecided()
    {
        string key = await AskAsync(Draft([b], [c], DecisionRule.SingleOwner, 10, DeadlineOutcome.CloseUndecided));
        int before = OutboxIds("Alice").Count;

        net.Clock.Advance(TimeSpan.FromHours(10));
        a.CheckDeadlines();

        RequestView asker = a.Find(key)!;
        Assert.Equal((RequestStatus.Undecided, 1L), (asker.Status, asker.Revision));
        Assert.Equal(before + 2, OutboxIds("Alice").Count);
        IRenderedComponent<RequestList> sent = pages.Render<RequestList>(a, p => p.Add(x => x.Mine, true));
        Assert.Equal("Undecided", sent.Find("span.status-pill").TextContent);

        await Network.PollAsync(a, b, c);
        foreach (VerdictApp app in new[] { b, c })
        {
            IRenderedComponent<RequestList> inbox = pages.Render<RequestList>(app, p => p.Add(x => x.Mine, false));
            IRenderedComponent<RequestPage> page = pages.Render<RequestPage>(app, p => p.Add(x => x.Key, key));
            inbox.WaitForAssertion(
                () => Assert.Equal("Undecided", inbox.Find("span.status-pill").TextContent), Wait.Limit);
            page.WaitForAssertion(() => Assert.Equal("Undecided", page.Find("span.status").TextContent), Wait.Limit);
        }
    }

    // AC-9: at an Escalate deadline the request stays open, shows "Escalated" everywhere, the asker gets the decide
    // control and its decision reaches every participant; participants only see that the asker decides.
    [Fact]
    public async Task Escalate_AtDeadline_AskerDecides()
    {
        string key = await AskAsync(Draft([b], [c], DecisionRule.SingleOwner, 10, DeadlineOutcome.Escalate));
        int before = OutboxIds("Alice").Count;

        net.Clock.Advance(TimeSpan.FromHours(10));
        a.CheckDeadlines();
        net.Clock.Advance(TimeSpan.FromMinutes(5));
        a.CheckDeadlines();

        RequestView asker = a.Find(key)!;
        Assert.Equal((RequestStatus.Open, 1L, true), (asker.Status, asker.Revision, asker.Escalated));
        Assert.Equal(before + 2, OutboxIds("Alice").Count);
        await Network.PollAsync(a, b, c);

        IRenderedComponent<RequestList> sent = pages.Render<RequestList>(a, p => p.Add(x => x.Mine, true));
        Assert.Equal("Escalated", sent.Find("span.status-pill").TextContent);
        IRenderedComponent<RequestPage> atA = pages.Render<RequestPage>(a, p => p.Add(x => x.Key, key));
        Assert.Equal("Escalated", atA.Find("span.status").TextContent);
        Assert.Equal("The deadline passed; you decide.", atA.Find("p.escalated").TextContent);
        Assert.Equal(2, atA.FindAll("[role=radiogroup] input.option-radio:not([disabled])").Count);
        Assert.Equal("Decide as proposer", atA.Find("button.asker-decide-button").TextContent);
        foreach (VerdictApp app in new[] { b, c })
        {
            IRenderedComponent<RequestList> inbox = pages.Render<RequestList>(app, p => p.Add(x => x.Mine, false));
            IRenderedComponent<RequestPage> page = pages.Render<RequestPage>(app, p => p.Add(x => x.Key, key));
            inbox.WaitForAssertion(
                () => Assert.Equal("Escalated", inbox.Find("span.status-pill").TextContent), Wait.Limit);
            page.WaitForAssertion(
                () => Assert.Equal("The deadline passed; the proposer decides.", page.Find("p.escalated").TextContent),
                Wait.Limit);
            Assert.Equal("Escalated", page.Find("span.status").TextContent);
            Assert.Empty(page.FindAll("section.asker-decide"));
        }

        Assert.Equal("Only the asker can decide after escalation.", b.DecideAsAsker(key, "o1"));
        atA.Find(".option[data-id=o2] input.option-radio").Change(true);
        atA.Find("button.asker-decide-button").Click();

        atA.WaitForAssertion(() => Assert.Equal("Decided: Postgres", atA.Find("span.status").TextContent), Wait.Limit);
        Assert.Empty(atA.FindAll(".asker-error"));
        Assert.Empty(atA.FindAll("section.asker-decide"));
        await Network.PollAsync(a, b, c);
        foreach (VerdictApp app in new[] { b, c })
        {
            IRenderedComponent<RequestPage> page = pages.Render<RequestPage>(app, p => p.Add(x => x.Key, key));
            page.WaitForAssertion(
                () => Assert.Equal("Decided: Postgres", page.Find("span.status").TextContent), Wait.Limit);
        }
    }

    // AC-10: a verdict the asker receives after a due CloseUndecided deadline the loop has not applied yet first
    // applies it: the verdict is refused, the request is Undecided and its update is sent.
    [Fact]
    public async Task DueDeadline_ReceivedVerdict_RefusedAfterOutcome()
    {
        string key = await AskAsync(Draft([b], [c], DecisionRule.SingleOwner, 10, DeadlineOutcome.CloseUndecided));
        Assert.Null(b.GiveVerdict(key, "o1", null));
        await b.PollOnceAsync(CancellationToken.None);
        net.Clock.Advance(TimeSpan.FromHours(10));
        int before = OutboxIds("Alice").Count;

        await a.PollOnceAsync(CancellationToken.None);

        Assert.Equal("The request is not open.", a.LastRefusal);
        RequestView asker = a.Find(key)!;
        Assert.Equal((RequestStatus.Undecided, 1L), (asker.Status, asker.Revision));
        Assert.Equal(before + 2, OutboxIds("Alice").Count);
        await Network.PollAsync(b, c);
        Assert.Equal(RequestStatus.Undecided, b.Find(key)!.Status);
    }

    // AC-10: the asker's own verdict and comment after a due CloseUndecided deadline are refused after the outcome.
    [Fact]
    public async Task DueDeadline_OwnVerdictAndComment_RefusedAfterOutcome()
    {
        string key = await AskAsync(Draft([a], [b], DecisionRule.SingleOwner, 10, DeadlineOutcome.CloseUndecided));
        net.Clock.Advance(TimeSpan.FromHours(10));
        int before = OutboxIds("Alice").Count;

        Assert.Equal("The request is not open.", a.GiveVerdict(key, "o1", null));

        RequestView asker = a.Find(key)!;
        Assert.Equal((RequestStatus.Undecided, 1L), (asker.Status, asker.Revision));
        Assert.Equal(before + 1, OutboxIds("Alice").Count);
        Assert.Equal("The request is not open.", a.Comment(key, "Too late."));
        Assert.Equal(before + 1, OutboxIds("Alice").Count);
    }

    // AC-10: a comment received after a due Escalate deadline first escalates, then is taken.
    [Fact]
    public async Task DueDeadline_ReceivedComment_TakenAfterEscalation()
    {
        string key = await AskAsync(Draft([b], [c], DecisionRule.SingleOwner, 10, DeadlineOutcome.Escalate));
        net.Clock.Advance(TimeSpan.FromHours(10));
        Assert.Null(c.Comment(key, "Still here."));
        await c.PollOnceAsync(CancellationToken.None);

        await a.PollOnceAsync(CancellationToken.None);

        RequestView asker = a.Find(key)!;
        Assert.Equal(0, a.RefusedCount);
        Assert.Equal((RequestStatus.Open, 2L, true), (asker.Status, asker.Revision, asker.Escalated));
        Assert.Equal("Still here.", Assert.Single(asker.Comments).Text);
    }

    // AC-11: Start runs the deadline loop without a relay URL: moving the clock past the interval and the deadline
    // closes the request without a direct CheckDeadlines call; after Stop the loop no longer runs.
    [Fact]
    public void Start_DeadlineLoop_RunsWithoutRelay()
    {
        VerdictApp solo = net.Open("Solo", 5);
        Assert.Null(solo.SaveSettings("Solo", ""));
        Assert.Null(solo.RelayUrl);
        ProposeDraft draft = Draft([solo], [], DecisionRule.SingleOwner, 1, DeadlineOutcome.CloseUndecided);
        Assert.Null(solo.Send(draft).Error);

        solo.Start();
        net.Clock.Advance(TimeSpan.FromHours(2));

        Waits.Until(() => solo.Sent[0].Status == RequestStatus.Undecided, "the deadline loop closes the request");
        IRenderedComponent<RequestList> sent = pages.Render<RequestList>(solo, p => p.Add(x => x.Mine, true));
        Assert.Equal("Undecided", sent.Find("span.status-pill").TextContent);

        solo.Stop();
        (string? second, string? error) = solo.Send(
            Draft([solo], [], DecisionRule.SingleOwner, 1, DeadlineOutcome.CloseUndecided));
        Assert.Null(error);
        net.Clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(RequestStatus.Open, solo.Find(second!)!.Status);
    }

    // AC-12 (jobs 711, 709 and 724; job 826 made the current version 6): a version 1 requests.json loads unchanged
    // (no reminder, not escalated, not decided by the asker, no Context source); the next save writes the current
    // version with the new fields; a version above it is refused with the fixed text and the file is left as it is.
    [Fact]
    public async Task RequestsFile_Version1_LoadsThenSavesTheCurrentVersion()
    {
        string key = await AskAsync(Draft([b], [], DecisionRule.SingleOwner, 72, DeadlineOutcome.Escalate));
        string folder = net.FolderOf("Alice");
        string path = Path.Combine(folder, RequestStore.FileName);
        StoredRequest original = StoredAt("Alice");
        JsonObject file = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.Equal(RequestStore.Version, (int)file["version"]!);
        file["version"] = 1;
        foreach (JsonNode? entry in file["requests"]!.AsArray())
        {
            // Job 996: droppedComments came with version 7.
            Assert.True(entry!.AsObject().Remove("droppedComments"));
            // Job 826: suggestions and argumentsChangedAt came with version 6.
            Assert.True(entry!["record"]!.AsObject().Remove("suggestions"));
            Assert.True(entry["record"]!.AsObject().Remove("argumentsChangedAt"));
            Assert.True(entry!.AsObject().Remove("reminded"));
            Assert.True(entry.AsObject().Remove("reopened"));
            Assert.True(entry["record"]!.AsObject().Remove("round"));
            Assert.True(entry["record"]!.AsObject().Remove("pastRounds"));
            Assert.True(entry["record"]!.AsObject().Remove("supersedes"));
            Assert.True(entry["record"]!.AsObject().Remove("escalatedAt"));
            Assert.True(entry["record"]!.AsObject().Remove("decidedByAsker"));
            Assert.True(entry["record"]!.AsObject().Remove("contextSource"));
        }

        File.WriteAllText(path, file.ToJsonString());
        byte[] version1 = File.ReadAllBytes(path);
        string copy = Path.Combine(folder, RequestStore.CopyFileName(1));

        StoredRequest loaded = StoredAt("Alice");
        Assert.False(File.Exists(copy));
        Assert.Equal(RequestRecords.ToBytes(original.Record), RequestRecords.ToBytes(loaded.Record));
        Assert.Equal((original.At, original.Revision), (loaded.At, loaded.Revision));
        Assert.Null(loaded.Reminded);
        Assert.Null(loaded.Record.EscalatedAt);
        Assert.False(loaded.Record.DecidedByAsker);
        Assert.Null(loaded.Record.ContextSource);

        VerdictApp reopened = net.Open("Alice", 11);
        Assert.Equal(RequestStatus.Open, reopened.Find(key)!.Status);
        Assert.Null(reopened.Comment(key, "Still open."));
        JsonObject saved = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.Equal(RequestStore.Version, (int)saved["version"]!);
        JsonObject request = saved["requests"]![0]!.AsObject();
        Assert.True(request.ContainsKey("reminded"));
        Assert.True(request.ContainsKey("reopened"));
        Assert.True(request["record"]!.AsObject().ContainsKey("escalatedAt"));
        Assert.True(request["record"]!.AsObject().ContainsKey("decidedByAsker"));
        Assert.True(request["record"]!.AsObject().ContainsKey("contextSource"));
        Assert.True(request["record"]!.AsObject().ContainsKey("round"));
        Assert.Equal(version1, File.ReadAllBytes(copy));
        Assert.False(File.Exists(Path.Combine(folder, RequestStore.CopyFileName(2))));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(copy));
        }

        saved["version"] = RequestStore.Version + 1;
        string refusedText = saved.ToJsonString();
        File.WriteAllText(path, refusedText);
        IdentityException refused = Assert.Throws<IdentityException>(() => new RequestStore(folder).Load());
        Assert.Equal("The request file is not valid.", refused.Message);
        Assert.Equal(refusedText, File.ReadAllText(path));
    }

    // Job 711 AC-3: a version 2 requests.json (before the Context source and, job 709, rounds) loads with no source
    // as round 1; the next save writes the current version.
    [Fact]
    public async Task RequestsFile_Version2_LoadsThenSavesTheCurrentVersion()
    {
        string key = await AskAsync(Draft([b], [], DecisionRule.SingleOwner, 72, DeadlineOutcome.Escalate));
        string folder = net.FolderOf("Alice");
        string path = Path.Combine(folder, RequestStore.FileName);
        StoredRequest original = StoredAt("Alice");
        JsonObject file = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        file["version"] = 2;
        foreach (JsonNode? entry in file["requests"]!.AsArray())
        {
            // Job 996: droppedComments came with version 7.
            Assert.True(entry!.AsObject().Remove("droppedComments"));
            // Job 826: suggestions and argumentsChangedAt came with version 6.
            Assert.True(entry!["record"]!.AsObject().Remove("suggestions"));
            Assert.True(entry["record"]!.AsObject().Remove("argumentsChangedAt"));
            Assert.True(entry!.AsObject().Remove("reopened"));
            Assert.True(entry["record"]!.AsObject().Remove("contextSource"));
            Assert.True(entry["record"]!.AsObject().Remove("round"));
            Assert.True(entry["record"]!.AsObject().Remove("pastRounds"));
            Assert.True(entry["record"]!.AsObject().Remove("supersedes"));
        }

        File.WriteAllText(path, file.ToJsonString());

        StoredRequest loaded = StoredAt("Alice");
        Assert.Equal(RequestRecords.ToBytes(original.Record), RequestRecords.ToBytes(loaded.Record));
        Assert.Null(loaded.Record.ContextSource);
        Assert.Equal(1, loaded.Record.Round);

        VerdictApp reopened = net.Open("Alice", 11);
        Assert.Null(reopened.Comment(key, "Still open."));
        JsonObject saved = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.Equal(RequestStore.Version, (int)saved["version"]!);
        string copy = Path.Combine(folder, RequestStore.CopyFileName(2));
        Assert.Equal(file.ToJsonString(), File.ReadAllText(copy));

        // A later version 2 file never overwrites the copy kept first; saves of a current file make no copy.
        Assert.Null(reopened.Comment(key, "Again."));
        Assert.Equal(file.ToJsonString(), File.ReadAllText(copy));
        File.WriteAllText(path, file.ToJsonString() + "\n");
        RequestStore store = new(folder);
        store.Save(store.Load());
        Assert.Equal(file.ToJsonString(), File.ReadAllText(copy));
        Assert.Equal(RequestStore.Version, (int)JsonNode.Parse(File.ReadAllText(path))!["version"]!);

        file["requests"]![0]!["record"]!.AsObject()["contextSource"] = null;
        File.WriteAllText(path, file.ToJsonString());
        IdentityException refused = Assert.Throws<IdentityException>(() => new RequestStore(folder).Load());
        Assert.Equal("The request file is not valid.", refused.Message);
    }

    // Job 709 AC-4: a version 3 requests.json (with the Context source, before rounds) loads as round 1, no past
    // rounds, superseding nothing, source kept; the next save writes the current version after keeping
    // requests.v3.json.
    [Fact]
    public async Task RequestsFile_Version3_LoadsThenSavesTheCurrentVersion()
    {
        string key = await AskAsync(Draft([b], [], DecisionRule.SingleOwner, 72, DeadlineOutcome.Escalate));
        string folder = net.FolderOf("Alice");
        string path = Path.Combine(folder, RequestStore.FileName);
        StoredRequest original = StoredAt("Alice");
        JsonObject file = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        file["version"] = 3;
        foreach (JsonNode? entry in file["requests"]!.AsArray())
        {
            // Job 996: droppedComments came with version 7.
            Assert.True(entry!.AsObject().Remove("droppedComments"));
            // Job 826: suggestions and argumentsChangedAt came with version 6.
            Assert.True(entry!["record"]!.AsObject().Remove("suggestions"));
            Assert.True(entry["record"]!.AsObject().Remove("argumentsChangedAt"));
            Assert.True(entry!.AsObject().Remove("reopened"));
            Assert.True(entry["record"]!.AsObject().Remove("round"));
            Assert.True(entry["record"]!.AsObject().Remove("pastRounds"));
            Assert.True(entry["record"]!.AsObject().Remove("supersedes"));
            Assert.True(entry["record"]!.AsObject().ContainsKey("contextSource"));
        }

        File.WriteAllText(path, file.ToJsonString());

        StoredRequest loaded = StoredAt("Alice");
        Assert.Equal(RequestRecords.ToBytes(original.Record), RequestRecords.ToBytes(loaded.Record));
        Assert.Equal(1, loaded.Record.Round);
        Assert.Empty(loaded.Record.PastRounds);
        Assert.Null(loaded.Record.Supersedes);

        VerdictApp reopened = net.Open("Alice", 11);
        Assert.Null(reopened.Comment(key, "Still open."));
        JsonObject saved = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.Equal(RequestStore.Version, (int)saved["version"]!);
        Assert.True(saved["requests"]![0]!["record"]!.AsObject().ContainsKey("round"));
        Assert.Equal(file.ToJsonString(), File.ReadAllText(Path.Combine(folder, RequestStore.CopyFileName(3))));

        file["requests"]![0]!["record"]!.AsObject()["round"] = 1;
        File.WriteAllText(path, file.ToJsonString());
        IdentityException refused = Assert.Throws<IdentityException>(() => new RequestStore(folder).Load());
        Assert.Equal("The request file is not valid.", refused.Message);
    }

    // Job 724 AC-6: a version 4 requests.json (no reopened) loads with no reopen time; a request reopened in it keeps
    // the old round start (the last past round's decision), so its reminder comes at R+16 h; the next save writes
    // the current version after keeping requests.v4.json as it was (owner-only), and a later version 4 file never
    // overwrites that copy.
    [Fact]
    public async Task RequestsFile_Version4_LoadsWithFallbackThenSavesTheCurrentVersion()
    {
        string key = await AskAsync(Draft([b], [], DecisionRule.SingleOwner, 72, DeadlineOutcome.CloseUndecided));
        Assert.Null(b.GiveVerdict(key, "o1", null));
        await Network.PollAsync(b, a);
        Assert.Equal(RequestStatus.Decided, a.Find(key)!.Status);
        net.Clock.Advance(TimeSpan.FromDays(10));
        DateTimeOffset reopenedAt = net.Clock.GetUtcNow();
        Assert.Null(a.Reopen(key, reopenedAt.AddHours(40)));
        Assert.Equal(reopenedAt, StoredAt("Alice").Reopened);

        string folder = net.FolderOf("Alice");
        string path = Path.Combine(folder, RequestStore.FileName);
        JsonObject file = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        file["version"] = 4;
        foreach (JsonNode? entry in file["requests"]!.AsArray())
        {
            // Job 996: droppedComments came with version 7.
            Assert.True(entry!.AsObject().Remove("droppedComments"));
            // Job 826: suggestions and argumentsChangedAt came with version 6.
            Assert.True(entry!["record"]!.AsObject().Remove("suggestions"));
            Assert.True(entry["record"]!.AsObject().Remove("argumentsChangedAt"));
            Assert.True(entry!.AsObject().Remove("reopened"));
        }

        File.WriteAllText(path, file.ToJsonString());
        byte[] version4 = File.ReadAllBytes(path);
        string copy = Path.Combine(folder, RequestStore.CopyFileName(4));
        StoredRequest loaded = StoredAt("Alice");
        Assert.Null(loaded.Reopened);
        Assert.Equal(2, loaded.Record.Round);
        Assert.False(File.Exists(copy));

        VerdictApp restarted = net.Open("Alice", 11);
        net.Clock.Advance(TimeSpan.FromHours(16) - TimeSpan.FromMinutes(1));
        restarted.CheckDeadlines();
        Assert.Null(StoredAt("Alice").Reminded);
        Assert.Equal(version4, File.ReadAllBytes(path));
        net.Clock.Advance(TimeSpan.FromMinutes(1));
        restarted.CheckDeadlines();
        Assert.Equal(reopenedAt.AddHours(16), StoredAt("Alice").Reminded);
        Assert.Null(StoredAt("Alice").Reopened);

        JsonObject saved = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.Equal(RequestStore.Version, (int)saved["version"]!);
        Assert.True(saved["requests"]![0]!.AsObject().ContainsKey("reopened"));
        Assert.Equal(version4, File.ReadAllBytes(copy));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(copy));
        }

        File.WriteAllText(path, file.ToJsonString() + "\n");
        RequestStore store = new(folder);
        store.Save(store.Load());
        Assert.Equal(version4, File.ReadAllBytes(copy));
        Assert.Equal(RequestStore.Version, (int)JsonNode.Parse(File.ReadAllText(path))!["version"]!);
    }

    // Job 826 AC-10: a version 5 requests.json (before suggestions) loads with no suggestions and no arguments change;
    // the next save writes the current version (job 996: 7) after keeping requests.v5.json as it was, and a later
    // version 5 file never overwrites that copy.
    [Fact]
    public async Task RequestsFile_Version5_LoadsWithoutSuggestionsThenSavesTheCurrentVersion()
    {
        string key = await AskAsync(Draft([b], [], DecisionRule.SingleOwner, 72, DeadlineOutcome.Escalate));
        string folder = net.FolderOf("Alice");
        string path = Path.Combine(folder, RequestStore.FileName);
        StoredRequest original = StoredAt("Alice");
        JsonObject file = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.Equal(RequestStore.Version, (int)file["version"]!);
        file["version"] = 5;
        foreach (JsonNode? entry in file["requests"]!.AsArray())
        {
            // Job 996: droppedComments came with version 7.
            Assert.True(entry!.AsObject().Remove("droppedComments"));
            Assert.True(entry!["record"]!.AsObject().Remove("suggestions"));
            Assert.True(entry["record"]!.AsObject().Remove("argumentsChangedAt"));
            Assert.True(entry.AsObject().ContainsKey("reopened"));
        }

        File.WriteAllText(path, file.ToJsonString());
        byte[] version5 = File.ReadAllBytes(path);
        string copy = Path.Combine(folder, RequestStore.CopyFileName(5));

        StoredRequest loaded = StoredAt("Alice");
        Assert.Equal(RequestRecords.ToBytes(original.Record), RequestRecords.ToBytes(loaded.Record));
        Assert.Empty(loaded.Record.Suggestions);
        Assert.Null(loaded.Record.ArgumentsChangedAt);
        Assert.False(File.Exists(copy));

        VerdictApp reopened = net.Open("Alice", 11);
        Assert.Null(reopened.Comment(key, "Still open."));
        JsonObject saved = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.Equal(RequestStore.Version, (int)saved["version"]!);
        JsonObject record = saved["requests"]![0]!["record"]!.AsObject();
        Assert.Equal("[]", record["suggestions"]!.ToJsonString());
        Assert.True(record.ContainsKey("argumentsChangedAt"));
        Assert.Equal(version5, File.ReadAllBytes(copy));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(copy));
        }

        File.WriteAllText(path, file.ToJsonString() + "\n");
        RequestStore store = new(folder);
        store.Save(store.Load());
        Assert.Equal(version5, File.ReadAllBytes(copy));
        Assert.Equal(RequestStore.Version, (int)JsonNode.Parse(File.ReadAllText(path))!["version"]!);
    }

    // Job 996 AC-11: a version 6 requests.json (before dropped comments) loads with none; the next save writes
    // version 7 with an empty droppedComments after keeping requests.v6.json as it was, and a later version 6 file
    // never overwrites that copy. A version 6 entry with droppedComments is refused.
    [Fact]
    public async Task RequestsFile_Version6_LoadsWithoutDroppedCommentsThenSavesVersion7()
    {
        string key = await AskAsync(Draft([b], [], DecisionRule.SingleOwner, 72, DeadlineOutcome.Escalate));
        string folder = net.FolderOf("Alice");
        string path = Path.Combine(folder, RequestStore.FileName);
        StoredRequest original = StoredAt("Alice");
        JsonObject file = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.Equal(7, (int)file["version"]!);
        file["version"] = 6;
        string withDropped = file.ToJsonString();
        foreach (JsonNode? entry in file["requests"]!.AsArray())
        {
            Assert.True(entry!.AsObject().Remove("droppedComments"));
            Assert.True(entry["record"]!.AsObject().ContainsKey("suggestions"));
        }

        File.WriteAllText(path, withDropped);
        IdentityException refused = Assert.Throws<IdentityException>(() => new RequestStore(folder).Load());
        Assert.Equal("The request file is not valid.", refused.Message);

        File.WriteAllText(path, file.ToJsonString());
        byte[] version6 = File.ReadAllBytes(path);
        string copy = Path.Combine(folder, RequestStore.CopyFileName(6));
        Assert.Equal("requests.v6.json", Path.GetFileName(copy));

        StoredRequest loaded = StoredAt("Alice");
        Assert.Equal(RequestRecords.ToBytes(original.Record), RequestRecords.ToBytes(loaded.Record));
        Assert.Empty(loaded.DroppedComments);
        Assert.False(File.Exists(copy));

        VerdictApp reopened = net.Open("Alice", 11);
        Assert.Empty(reopened.Find(key)!.DroppedComments);
        Assert.Null(reopened.Comment(key, "Still open."));
        JsonObject saved = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.Equal(7, (int)saved["version"]!);
        Assert.Equal("[]", saved["requests"]![0]!["droppedComments"]!.ToJsonString());
        Assert.Equal(version6, File.ReadAllBytes(copy));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(copy));
        }

        File.WriteAllText(path, file.ToJsonString() + "\n");
        RequestStore store = new(folder);
        store.Save(store.Load());
        Assert.Equal(version6, File.ReadAllBytes(copy));
        Assert.Equal(7, (int)JsonNode.Parse(File.ReadAllText(path))!["version"]!);
    }

    // Job 724 AC-5: version 5 keeps "reopened" in every entry and round-trips it, set and null, through a new store.
    [Fact]
    public async Task RequestsFile_Version5_RoundTripsReopened()
    {
        await AskAsync(Draft([b], [], DecisionRule.SingleOwner, 72, DeadlineOutcome.CloseUndecided));
        string folder = net.FolderOf("Alice");
        StoredRequest stored = StoredAt("Alice");
        DateTimeOffset at = Start.AddDays(3).AddMinutes(7);
        StoredRequest set = new()
        {
            Record = stored.Record,
            At = stored.At,
            Revision = stored.Revision,
            CommentIds = stored.CommentIds,
            Answered = stored.Answered,
            OwnVerdict = stored.OwnVerdict,
            Deliveries = stored.Deliveries,
            Reminded = null,
            Reopened = at,
        };
        new RequestStore(folder).Save([set, stored]);

        JsonObject file = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, RequestStore.FileName)))!.AsObject();
        Assert.Equal(RequestStore.Version, (int)file["version"]!);
        Assert.All(file["requests"]!.AsArray(), entry => Assert.True(entry!.AsObject().ContainsKey("reopened")));
        IReadOnlyList<StoredRequest> loaded = new RequestStore(folder).Load();
        Assert.Equal([at, null], loaded.Select(item => item.Reopened));
    }

    // Job 724 AC-7: a version 5 entry without "reopened", with it twice, with a value that is not a time or null, or
    // with an unknown key is refused with the fixed text and the file is left as it is.
    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("number")]
    [InlineData("text")]
    [InlineData("unknown")]
    public async Task RequestsFile_Version5_BadReopenedRefused(string bad)
    {
        await AskAsync(Draft([b], [], DecisionRule.SingleOwner, 72, DeadlineOutcome.CloseUndecided));
        string folder = net.FolderOf("Alice");
        string path = Path.Combine(folder, RequestStore.FileName);
        string good = File.ReadAllText(path);
        Assert.Contains("\"reopened\":null", good, StringComparison.Ordinal);
        string text = bad switch
        {
            "missing" => good.Replace(",\"reopened\":null", string.Empty, StringComparison.Ordinal),
            "duplicate" => good.Replace(
                "\"reopened\":null", "\"reopened\":null,\"reopened\":null", StringComparison.Ordinal),
            "number" => good.Replace("\"reopened\":null", "\"reopened\":5", StringComparison.Ordinal),
            "text" => good.Replace("\"reopened\":null", "\"reopened\":\"soon\"", StringComparison.Ordinal),
            _ => good.Replace("\"reopened\":null", "\"reopened\":null,\"reopenedBy\":null", StringComparison.Ordinal),
        };
        Assert.NotEqual(good, text);
        File.WriteAllText(path, text);

        IdentityException refused = Assert.Throws<IdentityException>(() => new RequestStore(folder).Load());

        Assert.Equal("The request file is not valid.", refused.Message);
        Assert.Equal(text, File.ReadAllText(path));
    }

    private static StoredRequest Copy(StoredRequest stored, RequestRecord record, DateTimeOffset? reminded)
    {
        return new StoredRequest
        {
            Record = record,
            At = stored.At,
            Revision = stored.Revision,
            CommentIds = stored.CommentIds,
            Answered = stored.Answered,
            OwnVerdict = stored.OwnVerdict,
            Deliveries = stored.Deliveries,
            Reminded = reminded,
            Reopened = stored.Reopened,
        };
    }

    /// <summary>A's Propose form: options SQLite and Postgres, the deadline <paramref name="hours"/> after
    /// now.</summary>
    private ProposeDraft Draft(
        VerdictApp[] deciders, VerdictApp[] consulted, DecisionRule rule, int hours, DeadlineOutcome outcome)
    {
        ProposeDraft draft = new()
        {
            Question = "Which database?",
            Rule = rule,
            Deadline = net.Clock.GetUtcNow().AddHours(hours),
            Outcome = outcome,
        };
        draft.Options[0].Title = "SQLite";
        draft.Options[1].Title = "Postgres";
        draft.Deciders.AddRange(deciders.Select(app => app.OwnId));
        draft.Consulted.AddRange(consulted.Select(app => app.OwnId));
        return draft;
    }

    /// <summary>A sends the draft and every instance polls once (the request reaches its participants).</summary>
    private async Task<string> AskAsync(ProposeDraft draft)
    {
        (string? key, string? error) = a.Send(draft);
        Assert.Null(error);
        await Network.PollAsync(a, b, c, d);
        return key!;
    }

    private List<string> OutboxIds(string name)
    {
        return new FileOutboxStore(net.FolderOf(name)).Items.Select(item => item.Id).ToList();
    }

    private StoredRequest StoredAt(string name)
    {
        return Assert.Single(new RequestStore(net.FolderOf(name)).Load());
    }

    private InstanceKeys Keys(string name)
    {
        return new KeyStore(Instances.Curve, new FixedRandomSource(99)).LoadOrCreate(net.FolderOf(name));
    }

    private async Task SealAndPostAsync(InstanceKeys from, InstanceKeys to, byte[] payload)
    {
        byte[] blob = Instances.Envelope.Seal(
            from, to.Identity("x"), ReminderMessages.Kind, payload, new FixedRandomSource(41));
        RelayPostResult result = await net.ClientFor(from).PostAsync(to.SigningKey, blob, CancellationToken.None);
        Assert.NotNull(result.MessageId);
    }

    /// <summary>One poll of <paramref name="app"/>: the blob is dropped with <paramref name="reason"/>, deleted from
    /// the relay, and the request file, the outbox and the revision are unchanged.</summary>
    private async Task ExpectDroppedAsync(VerdictApp app, string name, string reason, string key)
    {
        string requestsFile = Path.Combine(net.FolderOf(name), RequestStore.FileName);
        byte[] before = File.ReadAllBytes(requestsFile);
        int sentBefore = OutboxIds(name).Count;
        int refusedBefore = app.RefusedCount;
        long revisionBefore = app.Find(key)!.Revision;

        await app.PollOnceAsync(CancellationToken.None);

        Assert.Equal(refusedBefore + 1, app.RefusedCount);
        Assert.Equal(reason, app.LastRefusal);
        Assert.Equal(before, File.ReadAllBytes(requestsFile));
        Assert.Equal(sentBefore, OutboxIds(name).Count);
        Assert.Equal(revisionBefore, app.Find(key)!.Revision);
        Assert.Empty(await net.ClientFor(Keys(name)).FetchAsync(CancellationToken.None));
    }
}
