using AngleSharp.Dom;
using Bunit;
using Verdict.Core;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>The Propose form (AC-2), the request views of B and C (AC-4, AC-5) and the participant rows
/// (AC-6).</summary>
public sealed class RequestPageTests : IDisposable
{
    private readonly Trio trio = new();
    private readonly Pages pages = new();

    public void Dispose()
    {
        pages.Dispose();
        trio.Dispose();
    }

    // AC-2: every field is there; Send opens the request with what was filled in.
    [Fact]
    public void Propose_FillAndSend_OpensRequest()
    {
        string? sent = null;
        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(
            trio.A, p => p.Add(x => x.OnSent, key => sent = key));

        Assert.Equal(2, cut.FindAll(".option-draft").Count);
        Assert.Equal(["me", "Bob", "Carol"], cut.FindAll("li.person .person-name").Select(cell => cell.TextContent));
        Assert.Equal(4, cut.FindAll("input.rule-option").Count);
        Assert.Single(cut.FindAll("input.deadline"));
        Assert.Equal(2, cut.FindAll("select.outcome option").Count);
        cut.Find("button.add-option").Click();
        Assert.Equal(3, cut.FindAll(".option-draft").Count);
        cut.FindAll("button.remove-option")[2].Click();

        cut.Find("input.question").Input("Which database?");
        cut.Find("textarea.context").Input("We outgrow files.");
        cut.FindAll("input.option-title")[0].Input("SQLite");
        cut.FindAll("textarea.option-pros")[0].Input("small\nno server");
        cut.FindAll("input.option-title")[1].Input("Postgres");
        cut.FindAll("textarea.option-cons")[1].Input("a server");
        cut.FindAll("input.recommend")[1].Change(true);
        Row(cut, trio.B.OwnId).QuerySelector("input.role-decides")!.Change(true);
        Row(cut, trio.C.OwnId).QuerySelector("input.role-consulted")!.Change(true);
        cut.Find($"input.rule-option[value={nameof(DecisionRule.ConsultThenOwner)}]").Change(true);
        cut.Find("input.deadline").Change("2026-03-09T17:30");
        cut.Find("select.outcome").Change(nameof(DeadlineOutcome.Escalate));
        cut.Find("button.send").Click();

        cut.WaitForState(() => sent != null, Wait.Limit);
        Assert.Empty(cut.FindAll(".error"));
        RequestView view = Assert.Single(trio.A.Sent);
        Assert.Equal(view.Key, sent);
        Assert.Equal("Which database?", view.Question);
        Assert.Equal("We outgrow files.", view.Context);
        Assert.Equal(["SQLite", "Postgres"], view.Options.Select(option => option.Title));
        Assert.Equal(["small", "no server"], view.Options[0].Pros);
        Assert.True(view.Options[1].Recommended);
        Assert.Equal(DecisionRule.ConsultThenOwner, view.Rule);
        Assert.Equal(new DateTimeOffset(2026, 3, 9, 17, 30, 0, TimeSpan.Zero), view.Deadline);
        Assert.Equal([trio.B.OwnId, trio.C.OwnId], view.Participants.Select(person => person.Id));
        Assert.Equal(2, trio.A.Undelivered);
    }

    // AC-2, job 723 AC-10: a draft Open refuses disables Send with the model's text (role=status), sends nothing
    // and keeps the form.
    [Fact]
    public void Propose_Refused_ShowsReasonKeepsForm()
    {
        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(trio.A);
        cut.Find("input.question").Input("Which database?");
        cut.FindAll("input.option-title")[0].Input("SQLite");

        Assert.True(cut.Find("button.send").HasAttribute("disabled"));
        IElement check = cut.Find("span.check");
        Assert.Equal("status", check.GetAttribute("role"));
        Assert.False(string.IsNullOrEmpty(check.TextContent));
        Assert.Empty(cut.FindAll("p.error"));
        Assert.Equal("Which database?", cut.Find("input.question").GetAttribute("value"));
        Assert.Equal("SQLite", cut.FindAll("input.option-title")[0].GetAttribute("value"));
        Assert.Empty(trio.A.Sent);
        Assert.Empty(new FileOutboxStore(trio.Net.FolderOf("Alice")).Items);
    }

    // Job 708 AC-13: the Propose page states the reminder rule under the deadline.
    [Fact]
    public void Propose_DeadlineHint_StatesReminderRule()
    {
        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(trio.A);

        cut.WaitForAssertion(
            () => Assert.Equal(
                "Deciders who have not answered get one reminder a day before the deadline"
                + " (or halfway there, if sooner).",
                string.Join(" ", cut.Find("p.deadline-hint").TextContent.Split(
                    (char[]?)null, StringSplitOptions.RemoveEmptyEntries))),
            Wait.Limit);
    }

    // AC-4: B's request page shows question, context, options with pros and cons, the recommendation marked, and
    // the asker's name; C's too.
    [Fact]
    public async Task Request_ShowsEverythingToDeciderAndConsulted()
    {
        string key = await trio.AskAsync();

        foreach (VerdictApp app in new[] { trio.B, trio.C })
        {
            IRenderedComponent<RequestPage> cut = pages.Render<RequestPage>(app, p => p.Add(x => x.Key, key));
            Assert.Equal("Which database?", cut.Find("h1.question").TextContent);
            Assert.Equal("We outgrow files.\nPick one.", cut.Find("div.context").TextContent);
            Assert.Equal("Proposed by Alice", cut.Find("span.asker").TextContent);
            IReadOnlyList<IElement> options = cut.FindAll(".option");
            Assert.Equal(2, options.Count);
            Assert.Equal(
                ["small", "no server"], options[0].QuerySelectorAll("li.pro .text").Select(li => li.TextContent));
            Assert.Equal(["one writer"], options[0].QuerySelectorAll("li.con .text").Select(li => li.TextContent));
            Assert.Null(options[0].QuerySelector(".recommended"));
            Assert.NotNull(options[1].QuerySelector(".recommended"));
        }

        IRenderedComponent<RequestList> inbox = pages.Render<RequestList>(trio.B, p => p.Add(x => x.Mine, false));
        Assert.Equal("Which database?", inbox.Find("button.open").TextContent);
        Assert.Equal("Alice", inbox.Find(".asker").TextContent);
    }

    // AC-5: B's verdict control is disabled with the reason until C commented; C's comment reaches A and comes
    // back to B and C in A's update; B's verdict decides at A and A, B and C show Decided with the option.
    [Fact]
    public async Task Request_CommentThenVerdict_Decided()
    {
        string key = await trio.AskAsync();
        IRenderedComponent<RequestPage> atB = pages.Render<RequestPage>(trio.B, p => p.Add(x => x.Key, key));
        IRenderedComponent<RequestPage> atC = pages.Render<RequestPage>(trio.C, p => p.Add(x => x.Key, key));
        IRenderedComponent<RequestPage> atA = pages.Render<RequestPage>(trio.A, p => p.Add(x => x.Key, key));
        Assert.True(atB.Find("button.give-verdict").HasAttribute("disabled"));
        Assert.Equal(RequestService.ConsultPending, atB.Find("p.blocked span").TextContent);
        Assert.Empty(atC.FindAll("section.verdict"));

        atC.Find("textarea.comment-text").Change("Postgres, we have ops.");
        atC.Find("button.send-comment").Click();
        await Network.PollAsync(trio.C, trio.A);
        atA.WaitForAssertion(
            () => Assert.Equal("Postgres, we have ops.", atA.Find(".comment .text").TextContent), Wait.Limit);
        Assert.Equal("Carol", atA.Find(".comment .author").TextContent);
        await Network.PollAsync(trio.B, trio.C);

        atB.WaitForAssertion(() => Assert.False(atB.Find("button.give-verdict").HasAttribute("disabled")), Wait.Limit);
        atC.WaitForAssertion(
            () => Assert.Equal("Postgres, we have ops.", atC.Find(".comment .text").TextContent), Wait.Limit);
        atB.Find(".option[data-id=o2] input.option-radio").Change(true);
        atB.Find("input.verdict-reason").Change("Agreed.");
        atB.Find("button.give-verdict").Click();
        atB.WaitForAssertion(
            () => Assert.Equal(RequestService.VerdictSent, atB.Find("p.blocked span").TextContent), Wait.Limit);
        Assert.Empty(atB.FindAll(".verdict-error"));
        await Network.PollAsync(trio.B, trio.A, trio.B, trio.C);

        foreach (IRenderedComponent<RequestPage> cut in new[] { atA, atB, atC })
        {
            cut.WaitForAssertion(
                () => Assert.Equal("Decided: Postgres", cut.Find("span.status").TextContent), Wait.Limit);
        }
    }

    // Round 3 nit: until A's update lists B as answered, B's page shows the sent note and "Send again", which sends
    // the same option once more; after the update the button is gone and the note says the verdict is given.
    [Fact]
    public async Task Request_SendAgain_UntilAskerTakesIt()
    {
        ProposeDraft draft = trio.Draft();
        draft.Rule = DecisionRule.SingleOwner;
        draft.Consulted.Clear();
        Assert.Null(trio.A.Send(draft).Error);
        await Network.PollAsync(trio.A, trio.B);
        string key = Trio.KeyAt(trio.B);
        IRenderedComponent<RequestPage> atB = pages.Render<RequestPage>(trio.B, p => p.Add(x => x.Key, key));
        atB.Find(".option[data-id=o2] input.option-radio").Change(true);
        atB.Find("button.give-verdict").Click();

        atB.WaitForAssertion(
            () => Assert.Equal(RequestService.VerdictSent, atB.Find("p.blocked span").TextContent), Wait.Limit);
        Assert.Equal("Send again: Postgres", atB.Find("button.resend-verdict").GetAttribute("aria-label"));
        Assert.True(atB.Find("button.give-verdict").HasAttribute("disabled"));
        atB.Find("button.resend-verdict").Click();
        atB.WaitForState(() => trio.B.Undelivered == 2, Wait.Limit);
        Assert.Empty(atB.FindAll(".verdict-error"));
        Assert.Equal(2, trio.B.Undelivered);

        await Network.PollAsync(trio.B, trio.A, trio.B);
        atB.WaitForAssertion(() => Assert.Equal("Decided: Postgres", atB.Find("span.status").TextContent), Wait.Limit);
        Assert.Empty(atB.FindAll("button.resend-verdict"));
        // Job 729: the second, identical copy reaches A after the first decided the request; it is dropped quietly.
        Assert.Equal(0, trio.A.RefusedCount);
    }

    // AC-6: A's Sent page shows per participant the role, delivery state, comment count and the decider's answer;
    // C sees only whether the decider answered.
    [Fact]
    public async Task Sent_ShowsParticipantRows()
    {
        Assert.Null(trio.A.Send(trio.Draft()).Error);
        IRenderedComponent<RequestList> sent = pages.Render<RequestList>(trio.A, p => p.Add(x => x.Mine, true));
        Assert.Equal(["Decider", "Consulted"], sent.FindAll("td.role").Select(cell => cell.TextContent));
        Assert.Equal(
            ["not yet delivered", "not yet delivered"], sent.FindAll("td.delivery").Select(cell => cell.TextContent));
        Assert.Equal("Waiting", sent.FindAll("td.answer")[0].TextContent);

        await Network.PollAsync(trio.A, trio.B, trio.C);
        sent.WaitForAssertion(
            () => Assert.Equal(
                ["delivered", "delivered"], sent.FindAll("td.delivery").Select(cell => cell.TextContent)),
            Wait.Limit);
        string key = Trio.KeyAt(trio.C);
        Assert.Null(trio.C.Comment(key, "Fine."));
        await Network.PollAsync(trio.C, trio.A, trio.B, trio.C);
        sent.WaitForAssertion(
            () => Assert.Equal(["0", "1"], sent.FindAll("td.comments").Select(cell => cell.TextContent)), Wait.Limit);
        Assert.Null(trio.B.GiveVerdict(key, "o1", null));
        await Network.PollAsync(trio.B, trio.A, trio.B, trio.C);

        sent.WaitForAssertion(() => Assert.Equal("SQLite", sent.FindAll("td.answer")[0].TextContent), Wait.Limit);
        IRenderedComponent<RequestPage> atC = pages.Render<RequestPage>(trio.C, p => p.Add(x => x.Key, key));
        Assert.Equal("Answered", atC.FindAll("li.participant-chip .chip-state")[0].TextContent);
        Assert.Empty(atC.FindAll("td.delivery"));
        Assert.Empty(atC.FindAll(".chip-state.comments"));
    }

    // Job 758, AC-7: a peer's question that equals a fixed text shows as received under German: peer text never
    // goes through Texts.Fixed, which would give the German text.
    [Fact]
    public async Task PeerQuestion_EqualToAFixedText_StaysEnglishInGerman()
    {
        string question = "The question is blank.";
        Assert.Null(trio.B.SetLanguage(VerdictSettings.LanguageGerman));
        ProposeDraft draft = trio.Draft();
        draft.Question = question;
        draft.Options[0].Title = "The request is not known.";
        (string? sent, string? error) = trio.A.Send(draft);
        Assert.Null(error);
        Assert.NotNull(sent);
        await Network.PollAsync(trio.A, trio.B, trio.C);

        IRenderedComponent<RequestPage> cut = pages.Render<RequestPage>(
            trio.B, p => p.Add(x => x.Key, Trio.KeyAt(trio.B)));

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("article.request-detail")), Wait.Limit);
        Assert.Equal("Zurück", cut.Find("button.back").TextContent);
        Assert.Equal(question, cut.Find("h1.question").TextContent);
        Assert.Equal("The request is not known.", cut.FindAll(".option h2.title")[0].TextContent);
        Assert.Equal("Die Frage ist leer.", trio.B.Texts.Fixed(question));
    }

    private static IElement Row(IRenderedComponent<ProposePage> cut, string id)
    {
        return cut.FindAll("li.person").Single(row => row.GetAttribute("data-id") == id);
    }
}
