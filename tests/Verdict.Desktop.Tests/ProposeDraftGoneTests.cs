using AngleSharp.Dom;
using Bunit;
using Verdict.Core;

namespace Verdict.Desktop.Tests;

/// <summary>Job 726: the Propose page opened for a pushed draft that is gone (sent or discarded) says so in a status
/// notice and starts a new request not linked to Context (AC-1 to AC-5); <see cref="VerdictApp.FindDraft"/> finds
/// only this instance's drafts (AC-6).</summary>
public sealed class ProposeDraftGoneTests : IDisposable
{
    private readonly Solo solo = new();
    private readonly Pages pages = new();

    public void Dispose()
    {
        pages.Dispose();
        solo.Dispose();
    }

    // AC-1: an unknown key shows the gone notice as a status, no error, no "From Context" line and an empty form.
    [Fact]
    public void UnknownKey_ShowsGoneNotice_EmptyForm()
    {
        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(
            solo.App, p => p.Add(x => x.DraftKey, "unknown"));

        AssertGoneEmptyForm(cut);
    }

    // AC-2: the key of a draft that was sent behaves as an unknown key; the form is not filled from the request.
    [Fact]
    public void SentDraftKey_ShowsGoneNotice_FormNotFilled()
    {
        string key = TakeDraft();
        ProposeDraft form = ProposeDraft.From(Assert.Single(solo.App.Drafts));
        form.Deciders.Add(solo.App.OwnId);
        Assert.Equal((key, null), solo.App.Send(form));

        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(solo.App, p => p.Add(x => x.DraftKey, key));

        AssertGoneEmptyForm(cut);
        Assert.Equal("", cut.Find("input.question").GetAttribute("value") ?? "");
    }

    // AC-3: from the gone state, a valid Send creates a new request without a Context source.
    [Fact]
    public void UnknownKey_Send_CreatesNewRequest()
    {
        string? sent = null;
        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(solo.App, p => p
            .Add(x => x.DraftKey, "unknown")
            .Add(x => x.OnSent, key => sent = key));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("p.draft-gone")), Wait.Limit);

        cut.Find("input.question").Input("Which editor?");
        cut.FindAll("input.option-title")[0].Input("Vim");
        cut.FindAll("input.option-title")[1].Input("Emacs");
        Me(cut, solo.App.OwnId).QuerySelector("input.role-decides")!.Change(true);
        cut.Find("button.send").Click();

        cut.WaitForState(() => sent != null, Wait.Limit);
        Assert.NotNull(sent);
        Assert.NotEqual("unknown", sent);
        RequestView request = solo.App.Find(sent)!;
        Assert.Equal("Which editor?", request.Question);
        Assert.Null(request.ContextNote);
        Assert.Null(request.ContextKey);
        Assert.DoesNotContain(RequestService.DraftUnknown, cut.Markup, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll(".error"));
    }

    // AC-4: the shown draft is discarded while open: the notice shows, the "From Context" line goes, the typed text
    // stays, and Send creates a new request without a source instead of being refused.
    [Fact]
    public void DraftDiscardedWhileOpen_ShowsNotice_KeepsText_SendsNew()
    {
        string key = TakeDraft();
        string? sent = null;
        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(solo.App, p => p
            .Add(x => x.DraftKey, key)
            .Add(x => x.OnSent, sentKey => sent = sentKey));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("p.from-context")), Wait.Limit);
        cut.Find("input.question").Input("Which store, really?");

        Assert.Null(solo.App.DiscardDraft(key));

        cut.WaitForState(() => cut.FindAll("p.draft-gone").Count == 1, Wait.Limit);
        IElement notice = cut.Find("p.draft-gone");
        Assert.Equal(VerdictApp.DraftGoneWhileOpen, notice.TextContent);
        Assert.Equal("status", notice.GetAttribute("role"));
        Assert.Empty(cut.FindAll("p.from-context"));
        Assert.Equal("Which store, really?", cut.Find("input.question").GetAttribute("value"));
        Assert.Equal(
            ["SQLite", "Postgres"],
            cut.FindAll("input.option-title").Select(input => input.GetAttribute("value")));

        Me(cut, solo.App.OwnId).QuerySelector("input.role-decides")!.Change(true);
        cut.Find("button.send").Click();

        cut.WaitForState(() => sent != null, Wait.Limit);
        Assert.NotNull(sent);
        Assert.NotEqual(key, sent);
        RequestView request = solo.App.Find(sent)!;
        Assert.Equal("Which store, really?", request.Question);
        Assert.Null(request.ContextNote);
        Assert.Null(request.ContextKey);
        Assert.DoesNotContain(RequestService.DraftUnknown, cut.Markup, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll(".error"));
    }

    // AC-5: an existing draft shows no notice; the page's own send sends it in place and never shows the notice,
    // neither before OnSent nor on the refresh after it.
    [Fact]
    public void ExistingDraft_NoNotice_OwnSendShowsNone()
    {
        string key = TakeDraft();
        string? sent = null;
        string? markupAtSent = null;
        IRenderedComponent<ProposePage>? cut = null;
        cut = pages.Render<ProposePage>(solo.App, p => p
            .Add(x => x.DraftKey, key)
            .Add(x => x.OnSent, sentKey =>
            {
                sent = sentKey;
                markupAtSent = cut!.Markup;
            }));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("p.from-context")), Wait.Limit);
        Assert.Empty(cut.FindAll("p.draft-gone"));
        Assert.Equal("Which database?", cut.Find("input.question").GetAttribute("value"));

        Me(cut, solo.App.OwnId).QuerySelector("input.role-decides")!.Change(true);
        cut.Find("button.send").Click();

        cut.WaitForState(() => sent != null, Wait.Limit);
        Assert.Equal(key, sent);
        Assert.NotNull(markupAtSent);
        Assert.DoesNotContain("draft-gone", markupAtSent, StringComparison.Ordinal);
        RequestView request = solo.App.Find(key)!;
        Assert.Equal(RequestStatus.Open, request.Status);
        Assert.Equal("Projects/Queue.md", request.ContextNote);
        Assert.Equal("q-12", request.ContextKey);
        cut.Render();
        Assert.Empty(cut.FindAll("p.draft-gone"));
        Assert.Empty(cut.FindAll(".error"));
    }

    // AC-6: no key shows no notice.
    [Fact]
    public void NoKey_NoNotice()
    {
        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(solo.App);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("input.question")), Wait.Limit);
        Assert.Empty(cut.FindAll("p.draft-gone"));
        Assert.Empty(cut.FindAll(".error"));
    }

    // AC-6: FindDraft returns the own draft, and null for an unknown key and a sent request.
    [Fact]
    public void FindDraft_OwnDraftOnly()
    {
        string key = TakeDraft();

        Assert.Null(solo.App.FindDraft("unknown"));
        RequestView found = solo.App.FindDraft(key)!;
        Assert.Equal(key, found.Key);
        Assert.Equal(RequestStatus.Draft, found.Status);

        ProposeDraft form = ProposeDraft.From(found);
        form.Deciders.Add(solo.App.OwnId);
        Assert.Equal((key, null), solo.App.Send(form));
        Assert.Null(solo.App.FindDraft(key));
        Assert.NotNull(solo.App.Find(key));
    }

    // AC-6: a request received from a peer is not a draft of this instance.
    [Fact]
    public async Task FindDraft_ReceivedRequest_Null()
    {
        using Network net = new();
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Network.Introduce(alice, bob);
        ProposeDraft form = new() { Question = "Which database?" };
        form.Options[0].Title = "SQLite";
        form.Options[1].Title = "Postgres";
        form.Deciders.Add(bob.OwnId);
        (string? key, string? error) = alice.Send(form);
        Assert.Null(error);

        await Network.PollAsync(alice, bob);

        RequestView received = Assert.Single(bob.Inbox);
        Assert.NotNull(bob.Find(received.Key));
        Assert.Null(bob.FindDraft(received.Key));
        Assert.Null(alice.FindDraft(key!));
    }

    private static void AssertGoneEmptyForm(IRenderedComponent<ProposePage> cut)
    {
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("p.draft-gone")), Wait.Limit);
        IElement notice = cut.Find("p.draft-gone");
        Assert.Equal(VerdictApp.DraftGone, notice.TextContent);
        Assert.Equal("status", notice.GetAttribute("role"));
        Assert.Empty(cut.FindAll(".error"));
        Assert.Empty(cut.FindAll("p.from-context"));
        Assert.Equal("", cut.Find("input.question").GetAttribute("value") ?? "");
        Assert.Equal(
            ["", ""],
            cut.FindAll("input.option-title").Select(input => input.GetAttribute("value") ?? ""));
    }

    private static IElement Me(IRenderedComponent<ProposePage> cut, string ownId)
    {
        return cut.FindAll("li.person").Single(row => row.GetAttribute("data-id") == ownId);
    }

    /// <summary>Takes one pushed draft (two options, from Projects/Queue.md, key q-12) and returns its key.</summary>
    private string TakeDraft()
    {
        solo.Drop("a1.json", IntakeTests.Pushed("Which database?", "SQLite", "Postgres"));
        Assert.Equal(1, solo.App.TakeIntake());
        return Assert.Single(solo.App.Drafts).Key;
    }
}
