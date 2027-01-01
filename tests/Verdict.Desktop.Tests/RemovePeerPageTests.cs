using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Verdict.Core;
using Verdict.Identity;
using Verdict.Requests;

namespace Verdict.Desktop.Tests;

/// <summary>Job 1164: removing a peer on the Peers page, and what the other pages show afterwards. Every wait is for a
/// named state of the markup, bounded by <see cref="Wait.Limit"/>.</summary>
public sealed class RemovePeerPageTests : IDisposable
{
    // A name that says it is removed, and one with direction controls and markup.
    private const string FakeMark = "Anna (removed)";
    private const string Evil = "\u202E<b>Eve</b>";

    private readonly Network net = new();
    private readonly Pages pages = new();
    private readonly VerdictApp alice;
    private readonly VerdictApp bob;

    public RemovePeerPageTests()
    {
        alice = net.Open("Alice", 1, peerStore: net.PatientPeers("Alice"));
        bob = net.Open("Bob", 2);
    }

    public void Dispose()
    {
        pages.Dispose();
        net.Dispose();
    }

    // AC-16: the confirm step, Cancel, and a removal; English and German, with names that try to trick the page.
    [Theory]
    [InlineData("en", "Bob", "Remove", "Remove Bob", "Remove Bob from your peers?",
        "They are not told. Their open requests to you end on this computer.", "Cancel")]
    [InlineData("en", FakeMark, "Remove", "Remove Anna (removed)", "Remove Anna (removed) from your peers?",
        "They are not told. Their open requests to you end on this computer.", "Cancel")]
    [InlineData("de", "Bob", "Entfernen", "Bob entfernen", "Bob aus Ihren Kontakten entfernen?",
        "Die Person erfährt nichts davon. Offene Anfragen dieser Person an Sie enden auf diesem Computer.", "Abbrechen")]
    public void Peers_ConfirmStep_CancelAndRemove(
        string language, string name, string button, string label, string question, string note, string cancel)
    {
        Rename(bob, name);
        Network.Introduce(alice, bob);
        alice.SetLanguage(language);
        (BunitContext context, IRenderedComponent<PeersPage> cut) = PeersPageOf();
        // Read at the first render: bUnit writes the reference of an element that stays only then.
        string? heading = cut.Find("h2.section-title[tabindex='-1']").GetAttribute("blazor:elementreference");
        IElement remove = cut.Find("button.remove-peer");
        Assert.Equal((button, label), (remove.TextContent, remove.GetAttribute("aria-label")));
        Assert.Empty(cut.FindAll(".remove-step"));

        StaleClick.Click(cut, () => cut.Find("button.remove-peer"));

        Assert.Equal(question, cut.Find("#remove-question").TextContent.Trim());
        Assert.Equal(note, cut.Find("#remove-note").TextContent);
        Assert.Equal(button, cut.Find(".remove-confirm").TextContent);
        Assert.Equal(cancel, cut.Find(".remove-cancel").TextContent);
        IElement step = cut.Find(".remove-step");
        Assert.Equal("group", step.GetAttribute("role"));
        Assert.Equal("remove-question", step.GetAttribute("aria-labelledby"));
        Assert.Equal("remove-note", step.GetAttribute("aria-describedby"));
        AssertFocused(context, cut, ".remove-cancel", 1);

        StaleClick.Click(cut, () => cut.Find(".remove-cancel"));

        Assert.Empty(cut.FindAll(".remove-step"));
        AssertFocused(context, cut, "button.remove-peer", 2);
        Assert.Single(alice.Peers);

        StaleClick.Click(cut, () => cut.Find("button.remove-peer"));
        AssertFocused(context, cut, ".remove-cancel", 3);
        StaleClick.Click(cut, () => cut.Find(".remove-confirm"));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("li.peer")), Wait.Limit);
        cut.WaitForAssertion(() => Assert.Equal(4, FocusedIds(context).Count), Wait.Limit);
        Assert.False(string.IsNullOrEmpty(heading));
        Assert.Equal(heading, FocusedIds(context)[^1]);
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.Empty(alice.Peers);
    }

    // AC-16: while another program holds the identity lock the buttons are disabled and the busy text is announced.
    [Theory]
    [InlineData("en", "Removing the peer…")]
    [InlineData("de", "Der Kontakt wird entfernt…")]
    public void Peers_WhileTheRemovalRuns_ButtonsAreDisabledAndTheBusyTextIsAnnounced(string language, string busy)
    {
        Network.Introduce(alice, bob);
        alice.SetLanguage(language);
        (_, IRenderedComponent<PeersPage> cut) = PeersPageOf();
        StaleClick.Click(cut, () => cut.Find("button.remove-peer"));
        using (net.HoldLock("Alice"))
        {
            StaleClick.Click(cut, () => cut.Find(".remove-confirm"));

            cut.WaitForAssertion(
                () => Assert.Equal("true", cut.Find(".remove-confirm").GetAttribute("aria-busy")), Wait.Limit);
            Assert.All(cut.FindAll("li.peer button"), one => Assert.True(one.HasAttribute("disabled")));
            Assert.Equal(busy, cut.Find(".peers-busy[role=status]").TextContent);
            Assert.Single(alice.Peers);
        }

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("li.peer")), Wait.Limit);
        cut.WaitForAssertion(() => Assert.Equal("", cut.Find(".peers-busy").TextContent), Wait.Limit);
    }

    // AC-2, AC-16, AC-18: the refusal names each open request as a button that opens it; no peer text is in the
    // sentence and the question is cleaned.
    [Theory]
    [InlineData("en", RequestService.PeerInOpenRequests)]
    [InlineData("de", "Dieser Kontakt ist an offenen Anfragen von Ihnen beteiligt. Ziehen Sie diese zuerst zurück oder "
        + "entscheiden Sie sie, und entfernen Sie dann den Kontakt.")]
    public void Peers_InOpenRequests_TheRefusalListsThemAndOpensOne(string language, string text)
    {
        Rename(bob, Evil);
        Network.Introduce(alice, bob);
        string first = Send(alice, "\u202E<b>First</b>?", bob);
        string second = Send(alice, "Second?", bob);
        alice.SetLanguage(language);
        List<string> opened = [];
        (BunitContext context, IRenderedComponent<PeersPage> cut) = PeersPageOf(opened.Add);
        StaleClick.Click(cut, () => cut.Find("button.remove-peer"));

        StaleClick.Click(cut, () => cut.Find(".remove-confirm"));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".remove-error[role=alert]")), Wait.Limit);
        Assert.Equal(text, cut.Find(".remove-refusal").TextContent);
        Assert.DoesNotContain('\u202E', cut.Markup);
        Assert.Empty(cut.FindAll("b"));
        AssertFocused(context, cut, "button.remove-peer", 2);
        Dictionary<string, string> keys = new()
        {
            [SafeText.OneLine("\u202E<b>First</b>?")] = first,
            ["Second?"] = second,
        };
        List<string> questions = cut.FindAll("button.open-blocking").Select(one => one.TextContent).ToList();
        Assert.Equal(keys.Keys.Order(StringComparer.Ordinal), questions.Order(StringComparer.Ordinal));
        for (int index = 0; index < questions.Count; index++)
        {
            int at = index;
            StaleClick.Click(cut, () => cut.FindAll("button.open-blocking")[at]);
            Assert.Equal(keys[questions[index]], opened[index]);
        }

        Assert.Single(alice.Peers);
    }

    // AC-16: a blocking request opens in the app, and Back returns to the Peers page.
    [Fact]
    public void App_ABlockingRequestOpens()
    {
        Network.Introduce(alice, bob);
        Send(alice, "Which database?", bob);
        IRenderedComponent<App> cut = RenderApp();
        StaleClick.Click(cut, () => PeersLink(cut));
        StaleClick.Click(cut, () => cut.Find("button.remove-peer"));
        StaleClick.Click(cut, () => cut.Find(".remove-confirm"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button.open-blocking")), Wait.Limit);

        StaleClick.Click(cut, () => cut.Find("button.open-blocking"));

        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<RequestPage>()), Wait.Limit);
        Assert.Contains("Which database?", cut.FindComponent<RequestPage>().Markup, StringComparison.Ordinal);
        StaleClick.Click(cut, () => cut.Find("button.back"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<PeersPage>()), Wait.Limit);
    }

    // AC-17, AC-18: the Ended section, the pill, the mark outside the name, and the badge.
    [Theory]
    [InlineData("en", "Ended", "removed")]
    [InlineData("de", "Beendet", "entfernt")]
    public async Task Inbox_EndedRequestsInTheirOwnSection(string language, string ended, string mark)
    {
        VerdictApp carol = net.Open("Carol", 3);
        Rename(bob, FakeMark);
        Network.Introduce(alice, bob, carol);
        string gone = Send(bob, "Which editor?", alice);
        string open = Send(carol, "Which font?", alice);
        await Network.PollAsync(bob, carol, alice);
        alice.SetLanguage(language);
        IRenderedComponent<RequestList> cut = pages.Render<RequestList>(alice, p => p.Add(x => x.Mine, false));
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".request").Count), Wait.Limit);
        Assert.Empty(cut.FindAll(".ended-section"));
        Assert.Empty(cut.FindAll(".removed-mark"));
        IRenderedComponent<App> app = RenderApp();
        Assert.Equal("2", app.Find(".nav-badge").TextContent);

        Assert.Null(alice.RemovePeer(bob.OwnId).Refusal);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ended-section .request")), Wait.Limit);
        Assert.Equal(ended, cut.Find(".ended-section h2").TextContent);
        IElement row = cut.Find(".ended-section .request");
        Assert.Equal(gone, row.GetAttribute("data-key"));
        Assert.Equal(ended, row.QuerySelector(".inbox-row-right span")!.TextContent);
        Assert.Empty(row.QuerySelectorAll(".unread-dot"));
        Assert.Equal(FakeMark, row.QuerySelector(".asker")!.TextContent);
        Assert.Equal(mark, row.QuerySelector(".removed-mark")!.TextContent);
        Assert.Null(row.QuerySelector(".asker .removed-mark"));
        IElement other = Assert.Single(cut.FindAll(".request"), one => one.GetAttribute("data-key") == open);
        Assert.Null(other.Closest(".ended-section"));
        Assert.Null(other.QuerySelector(".removed-mark"));
        app.WaitForAssertion(() => Assert.Equal("1", app.Find(".nav-badge").TextContent), Wait.Limit);
    }

    // AC-3, AC-17: the open Request page turns into the ended one: the banner, the pill, no controls, the own answer.
    [Theory]
    [InlineData("en", RequestService.EndedPeerRemoved, "Ended")]
    [InlineData("de", "Die Person, die das gefragt hat, gehört nicht mehr zu Ihren Kontakten, daher ist die Anfrage "
        + "hier beendet. Fügen Sie sie wieder hinzu, um die Anfrage wieder zu öffnen.", "Beendet")]
    public async Task RequestPage_PeerRemoved_ShowsTheBannerAndNoControls(string language, string text, string pill)
    {
        Rename(bob, Evil);
        Network.Introduce(alice, bob);
        string key = Send(bob, "Which editor?", alice);
        await Network.PollAsync(bob, alice);
        Assert.Null(alice.GiveVerdict(key, "o2", "Faster."));
        alice.SetLanguage(language);
        IRenderedComponent<RequestPage> cut = pages.Render<RequestPage>(alice, p => p.Add(x => x.Key, key));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".comment-composer")), Wait.Limit);
        Assert.Empty(cut.FindAll(".ended-banner"));

        Assert.Null(alice.RemovePeer(bob.OwnId).Refusal);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ended-banner[role=status]")), Wait.Limit);
        Assert.Equal(text, cut.Find(".ended-text").TextContent);
        Assert.Contains("Postgres", cut.Find(".ended-answer").TextContent, StringComparison.Ordinal);
        Assert.Contains(cut.FindAll("span"), span => span.TextContent == pill && span.ClassName!.Contains("pill"));
        AssertNoControls(cut);
        Assert.Equal(SafeText.OneLine(Evil), cut.Find("span.asker .asker-name").TextContent);
        Assert.NotEmpty(cut.FindAll(".removed-mark"));
        Assert.DoesNotContain('\u202E', cut.Markup);

        Assert.Null(alice.AddPeer(bob.OwnCard!));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ended-banner")), Wait.Limit);
        Assert.Single(cut.FindAll(".comment-composer"));
        Assert.Empty(cut.FindAll(".removed-mark"));
    }

    // AC-11, AC-17: added again after the deadline: the other text, still no controls.
    [Theory]
    [InlineData("en", RequestService.EndedDeadlinePassed)]
    [InlineData("de", "Die Frist dieser Anfrage ist abgelaufen, daher ist sie hier beendet und kann nicht mehr "
        + "beantwortet werden.")]
    public async Task RequestPage_DeadlinePassed_ShowsTheOtherText(string language, string text)
    {
        Network.Introduce(alice, bob);
        ProposeDraft draft = Draft("Which editor?", alice);
        draft.Deadline = net.Clock.GetUtcNow().AddDays(1);
        draft.Outcome = DeadlineOutcome.CloseUndecided;
        (string? key, string? error) = bob.Send(draft);
        Assert.Null(error);
        await Network.PollAsync(bob, alice);
        Assert.Null(alice.RemovePeer(bob.OwnId).Refusal);
        net.Clock.Advance(TimeSpan.FromDays(2));
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        alice.SetLanguage(language);

        IRenderedComponent<RequestPage> cut = pages.Render<RequestPage>(alice, p => p.Add(x => x.Key, key!));

        cut.WaitForAssertion(() => Assert.Equal(text, cut.Find(".ended-text").TextContent), Wait.Limit);
        Assert.Empty(cut.FindAll(".ended-answer"));
        AssertNoControls(cut);
    }

    // An ended request does not also say that the proposer decides.
    [Fact]
    public async Task RequestPage_EndedAfterEscalation_ShowsNoEscalatedNote()
    {
        Network.Introduce(alice, bob);
        ProposeDraft draft = Draft("Which editor?", alice);
        draft.Deadline = net.Clock.GetUtcNow().AddDays(1);
        draft.Outcome = DeadlineOutcome.Escalate;
        (string? key, string? error) = bob.Send(draft);
        Assert.Null(error);
        await Network.PollAsync(bob, alice);
        net.Clock.Advance(TimeSpan.FromDays(2));
        bob.CheckDeadlines();
        await Network.PollAsync(bob, alice);
        IRenderedComponent<RequestPage> cut = pages.Render<RequestPage>(alice, p => p.Add(x => x.Key, key!));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".escalated")), Wait.Limit);

        Assert.Null(alice.RemovePeer(bob.OwnId).Refusal);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ended-banner")), Wait.Limit);
        Assert.Empty(cut.FindAll(".escalated"));
    }

    // With only ended requests the Inbox does not say that there are none.
    [Fact]
    public async Task Inbox_OnlyEndedRequests_ShowsNoEmptyState()
    {
        Network.Introduce(alice, bob);
        Send(bob, "Which editor?", alice);
        await Network.PollAsync(bob, alice);
        IRenderedComponent<RequestList> cut = pages.Render<RequestList>(alice, p => p.Add(x => x.Mine, false));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".request")), Wait.Limit);

        Assert.Null(alice.RemovePeer(bob.OwnId).Refusal);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ended-section .request")), Wait.Limit);
        Assert.Empty(cut.FindComponents<EmptyState>());
    }

    // The refusal goes away when the requests it names close while the page is open.
    [Fact]
    public void Peers_BlockingRequestsClose_TheRefusalGoes()
    {
        Network.Introduce(alice, bob);
        string key = Send(alice, "Which database?", bob);
        (_, IRenderedComponent<PeersPage> cut) = PeersPageOf();
        StaleClick.Click(cut, () => cut.Find("button.remove-peer"));
        StaleClick.Click(cut, () => cut.Find(".remove-confirm"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button.open-blocking")), Wait.Limit);

        Assert.Null(alice.Withdraw(key, null));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".remove-error")), Wait.Limit);
        Assert.Single(alice.Peers);
    }

    // AC-4, AC-18: participants, comments and reasons of an old request carry the mark beside the name.
    [Fact]
    public async Task OldRequest_TheMarkStandsBesideEachName()
    {
        Rename(bob, FakeMark);
        Network.Introduce(alice, bob);
        string key = Send(alice, "Which database?", bob);
        await Network.PollAsync(alice, bob);
        Assert.Null(bob.Comment(key, "Fine."));
        Assert.Null(bob.GiveVerdict(key, "o1", "Small."));
        await Network.PollAsync(bob, alice);
        Assert.Null(alice.RemovePeer(bob.OwnId).Refusal);

        IRenderedComponent<RequestPage> cut = pages.Render<RequestPage>(alice, p => p.Add(x => x.Key, key));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".comment .removed-mark")), Wait.Limit);
        Assert.Single(cut.FindAll("li.participant-chip .removed-mark"));
        Assert.True(cut.FindAll(".removed-mark").Count >= 3);
        IRenderedComponent<RequestList> sent = pages.Render<RequestList>(alice, p => p.Add(x => x.Mine, true));
        sent.WaitForAssertion(() => Assert.Single(sent.FindAll(".removed-mark")), Wait.Limit);

        Assert.All(
            cut.FindAll(".removed-mark").Concat(sent.FindAll(".removed-mark")),
            mark =>
            {
                Assert.Equal("removed", mark.TextContent);
                Assert.Null(mark.Closest(".truncate"));
            });
    }

    // AC-19
    [Fact]
    public void Propose_ARemovedPersonLeavesTheForm_TheRestStays()
    {
        VerdictApp carol = net.Open("Carol", 3);
        Network.Introduce(alice, bob, carol);
        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(alice);
        cut.Find("input.question").Input("Which database?");
        StaleClick.Change(cut, () => cut.Find($"li.person[data-id='{bob.OwnId}'] input.role-decides"), "on");
        StaleClick.Change(cut, () => cut.Find($"li.person[data-id='{carol.OwnId}'] input.role-consulted"), "on");

        Assert.Null(alice.RemovePeer(bob.OwnId).Refusal);

        // The list also has me.
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("li.person").Count), Wait.Limit);
        Assert.Equal("Which database?", cut.Find("input.question").GetAttribute("value"));
        Assert.True(cut.Find($"li.person[data-id='{carol.OwnId}'] input.role-consulted").HasAttribute("checked"));
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("li.person").Count), Wait.Limit);
        Assert.False(cut.Find($"li.person[data-id='{bob.OwnId}'] input.role-decides").HasAttribute("checked"));
    }

    private static void AssertNoControls(IRenderedComponent<RequestPage> cut)
    {
        Assert.Empty(cut.FindAll(".comment-composer, .suggest-tools, input, textarea"));
        Assert.All(cut.FindAll("button"), button => Assert.Contains("back", button.ClassList));
    }

    private static void AssertFocused(
        BunitContext context, IRenderedComponent<PeersPage> cut, string selector, int calls)
    {
        cut.WaitForAssertion(
            () =>
            {
                List<string?> focused = FocusedIds(context);
                Assert.Equal(calls, focused.Count);
                Assert.Equal(cut.Find(selector).GetAttribute("blazor:elementreference"), focused[^1]);
            },
            Wait.Limit);
    }

    private static List<string?> FocusedIds(BunitContext context)
    {
        return context.JSInterop.Invocations
            .Where(call => call.Identifier.EndsWith("focus", StringComparison.Ordinal))
            .Select(call => call.Arguments[0] is ElementReference reference ? reference.Id : null)
            .ToList();
    }

    private void Rename(VerdictApp app, string name)
    {
        Assert.Null(app.SaveSettings(name, net.RelayUrl.AbsoluteUri));
    }

    private static ProposeDraft Draft(string question, VerdictApp decider)
    {
        ProposeDraft draft = new() { Question = question, Rule = DecisionRule.SingleOwner };
        draft.Options[0].Title = "SQLite";
        draft.Options[1].Title = "Postgres";
        draft.Deciders.Add(decider.OwnId);
        return draft;
    }

    private static string Send(VerdictApp from, string question, VerdictApp decider)
    {
        (string? key, string? error) = from.Send(Draft(question, decider));
        Assert.Null(error);
        return key!;
    }

    private static IElement PeersLink(IRenderedComponent<App> cut)
    {
        return cut.FindAll(".nav-item").Single(item => item.QuerySelector(".nav-label")!.TextContent == "Peers");
    }

    private (BunitContext Context, IRenderedComponent<PeersPage> Cut) PeersPageOf(Action<string>? onOpen = null)
    {
        BunitContext context = pages.For(alice);
        IRenderedComponent<PeersPage> cut = context.Render<PeersPage>(p => p.Add(x => x.OnOpen, onOpen ?? (_ => { })));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.peer")), Wait.Limit);
        return (context, cut);
    }

    private IRenderedComponent<App> RenderApp()
    {
        BunitContext context = pages.For(alice);
        context.Services.AddSingleton(new StartResult(alice, null));
        return context.Render<App>();
    }
}
