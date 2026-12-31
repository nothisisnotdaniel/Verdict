using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Core.Relay;
using Verdict.Core.Tests.Identity;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 1159: the pages of one program while another one works on the same data folder. The page belongs to
/// <c>shown</c>; <c>other</c> is the second program of Bob; Alice asks.</summary>
public sealed class SharedRequestPageTests : IDisposable
{
    private const string English =
        "This request was already answered in another app on this computer. Your answer was not sent.";

    private const string German =
        "Diese Anfrage wurde bereits in einer anderen App auf diesem Computer beantwortet. Ihre Antwort wurde nicht "
        + "gesendet.";

    private readonly Network net = new();
    private readonly Pages pages = new();
    private readonly VerdictApp alice;
    private readonly VerdictApp shown;
    private readonly VerdictApp other;

    public SharedRequestPageTests()
    {
        alice = net.Open("Alice", 1);
        shown = net.Open("Bob", 2, inviteReplyLockWait: TimeSpan.Zero);
        Network.Introduce(alice, shown);
        other = net.Open("Bob", 12);
    }

    public void Dispose()
    {
        pages.Dispose();
        net.Dispose();
    }

    // AC-11: a click after the other program's answer shows that answer, the sentence and the texts not sent.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARefusedClickShowsTheGivenAnswerAndTheTypedTexts(bool german)
    {
        if (german)
        {
            Assert.Null(shown.SetLanguage(VerdictSettings.LanguageGerman));
        }

        string key = await AskAsync();
        IRenderedComponent<RequestPage> cut = Render(shown, key);
        Choose(cut, "o2");
        StaleClick.Change(cut, () => cut.Find("input.verdict-reason"), "We know it.");
        StaleClick.Act(cut, () => cut.Find("textarea.comment-text"), field => field.Input("Half a comm"));
        Assert.Null(other.GiveVerdict(key, "o1", null));

        Decide(cut);

        AssertNotice(cut, german ? German : English, "We know it.", "Half a comm");
        Assert.Equal(
            german ? "Ihre Begründung, nicht gesendet:" : "Your reason, not sent:",
            cut.FindAll(".unsent-label")[0].TextContent);
        Assert.Equal(
            german ? "Ihr Kommentar, nicht gesendet:" : "Your comment, not sent:",
            cut.FindAll(".unsent-label")[1].TextContent);
        Assert.Contains("SQLite", cut.Find("section.verdict").TextContent, StringComparison.Ordinal);
        Assert.Equal("o1", shown.Find(key)!.OwnVerdictId);
        Assert.Single(new FileOutboxStore(net.FolderOf("Bob")).Items);
    }

    // AC-11: the other program's answer arrives through the sync while the user types; no field has lost focus.
    [Fact]
    public async Task AnAnswerArrivingWhileTypingShowsTheTypedTexts()
    {
        string key = await AskAsync();
        IRenderedComponent<RequestPage> cut = Render(shown, key);
        StaleClick.Act(cut, () => cut.Find("input.verdict-reason"), field => field.Input("We kn"));
        StaleClick.Act(cut, () => cut.Find("textarea.comment-text"), field => field.Input("Half"));
        Assert.Null(other.GiveVerdict(key, "o1", null));
        AssertNoNotice(cut);

        shown.Service.SyncFolder();

        AssertNotice(cut, English, "We kn", "Half");
        Assert.True(cut.Find("button.give-verdict").HasAttribute("disabled"));
    }

    // AC-11: with nothing typed or chosen no answer was lost, so the page shows the other program's answer only.
    [Fact]
    public async Task AnAnswerArrivingOnAnUntouchedPageBringsNoNotice()
    {
        string key = await AskAsync();
        IRenderedComponent<RequestPage> cut = Render(shown, key);
        Assert.Null(other.GiveVerdict(key, "o1", null));

        shown.Service.SyncFolder();

        cut.WaitForAssertion(
            () => Assert.Contains("SQLite", cut.Find("section.verdict").TextContent, StringComparison.Ordinal),
            Wait.Limit);
        Assert.True(cut.Find("button.give-verdict").HasAttribute("disabled"));
        AssertNoNotice(cut);
    }

    // AC-11: a chosen card alone is an answer not sent.
    [Fact]
    public async Task AnAnswerArrivingAfterChoosingACardShowsTheNotice()
    {
        string key = await AskAsync();
        IRenderedComponent<RequestPage> cut = Render(shown, key);
        Choose(cut, "o2");
        Assert.Null(other.GiveVerdict(key, "o1", null));

        shown.Service.SyncFolder();

        cut.WaitForAssertion(
            () => Assert.Equal(English, cut.Find(".answered-elsewhere-text").TextContent), Wait.Limit);
        Assert.Empty(cut.FindAll(".unsent-label"));
    }

    // AC-11: also when that answer closed the request, so the decide box and the comment field are gone.
    [Fact]
    public async Task AnAnswerThatClosedTheRequestShowsTheTypedTexts()
    {
        string key = await AskAsync();
        IRenderedComponent<RequestPage> cut = Render(shown, key);
        StaleClick.Act(cut, () => cut.Find("input.verdict-reason"), field => field.Input("We kn"));
        StaleClick.Act(cut, () => cut.Find("textarea.comment-text"), field => field.Input("Half"));
        Assert.Null(other.GiveVerdict(key, "o1", null));
        await Network.PollAsync(other, alice, other);
        Assert.Equal(RequestStatus.Decided, other.Find(key)!.Status);

        shown.Service.SyncFolder();

        AssertNotice(cut, English, "We kn", "Half");
        Assert.Contains("SQLite", cut.Find(".answered-elsewhere-answer").TextContent, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("button.give-verdict"));
    }

    // AC-11: an answer given on this page brings no such notice, neither at once nor after a sync, and nor does one
    // that was there when the page opened.
    [Fact]
    public async Task AnAnswerOfThisPageBringsNoNotice()
    {
        string key = await AskAsync();
        IRenderedComponent<RequestPage> cut = Render(shown, key);
        Choose(cut, "o2");
        StaleClick.Change(cut, () => cut.Find("input.verdict-reason"), "We know it.");

        Decide(cut);

        cut.WaitForAssertion(
            () => Assert.Equal(RequestService.VerdictSent, cut.Find("p.blocked span").TextContent), Wait.Limit);
        AssertNoNotice(cut);
        await Network.PollAsync(shown, alice, other);
        shown.Service.SyncFolder();
        cut.WaitForAssertion(
            () => Assert.Equal("Decided: Postgres", cut.Find("span.status").TextContent), Wait.Limit);
        AssertNoNotice(cut);
        AssertNoNotice(Render(other, key));
    }

    // AC-11: the proposer's own decision after a deadline, made in the other program first.
    [Fact]
    public void AProposersDecisionOfTheOtherShowsTheNotice()
    {
        VerdictApp second = net.Open("Alice", 11);
        ProposeDraft draft = Draft();
        draft.Deadline = Network.Start.AddHours(10);
        draft.Outcome = DeadlineOutcome.Escalate;
        (string? key, string? error) = alice.Send(draft);
        Assert.Null(error);
        net.Clock.Advance(TimeSpan.FromHours(10));
        alice.CheckDeadlines();
        second.Service.SyncFolder();
        IRenderedComponent<RequestPage> cut = Render(second, key!);
        Choose(cut, "o2");
        Assert.Null(alice.DecideAsAsker(key!, "o1"));

        StaleClick.Click(cut, () => cut.Find("button.asker-decide-button"));

        cut.WaitForAssertion(
            () => Assert.Equal(English, cut.Find(".answered-elsewhere-text").TextContent), Wait.Limit);
        Assert.Equal("Decided: SQLite", cut.Find("span.status").TextContent);
        Assert.Empty(cut.FindAll(".unsent-reason, .unsent-comment"));
        // Where the box with the button was: above the participants.
        Assert.Equal(
            "participants-section", cut.Find(".answered-elsewhere").NextElementSibling!.ClassName);
    }

    // AC-11: a proposer who is also a decider answers in the verdict box, so the notice stands below the comments.
    [Fact]
    public void AProposersOwnVerdictOfTheOtherShowsTheNoticeAtTheVerdictBox()
    {
        VerdictApp second = net.Open("Alice", 11);
        ProposeDraft draft = Draft();
        draft.Deciders.Clear();
        draft.Deciders.Add(alice.OwnId);
        draft.Deciders.Add(shown.OwnId);
        draft.Rule = DecisionRule.AllAgree;
        (string? key, string? error) = alice.Send(draft);
        Assert.Null(error);
        second.Service.SyncFolder();
        IRenderedComponent<RequestPage> cut = Render(second, key!);
        Choose(cut, "o2");
        Assert.Null(alice.GiveVerdict(key!, "o1", null));

        second.Service.SyncFolder();

        cut.WaitForAssertion(
            () => Assert.Equal(English, cut.Find(".answered-elsewhere-text").TextContent), Wait.Limit);
        Assert.Equal(
            "comments section-block", cut.Find(".answered-elsewhere").PreviousElementSibling!.ClassName);
    }

    // AC-7: while the folder is in use the click names that and the typed text stays; afterwards it goes through.
    [Fact]
    public async Task WithTheFolderInUseTheTypedTextStays()
    {
        string key = await AskAsync();
        IRenderedComponent<RequestPage> cut = Render(shown, key);
        Choose(cut, "o2");
        StaleClick.Change(cut, () => cut.Find("input.verdict-reason"), "We know it.");
        StaleClick.Change(cut, () => cut.Find("textarea.comment-text"), "Mind the writers.");

        using (net.HoldLock("Bob"))
        {
            Decide(cut);
            cut.WaitForAssertion(
                () => Assert.Equal(RequestService.FolderInUse, cut.Find(".verdict-error").TextContent), Wait.Limit);
            StaleClick.Click(cut, () => cut.Find("button.send-comment"));
            cut.WaitForAssertion(
                () => Assert.Equal(RequestService.FolderInUse, cut.Find(".comment-error").TextContent), Wait.Limit);
        }

        Assert.Equal("We know it.", cut.Find("input.verdict-reason").GetAttribute("value"));
        Assert.Equal("Mind the writers.", cut.Find("textarea.comment-text").GetAttribute("value"));
        Assert.Empty(new FileOutboxStore(net.FolderOf("Bob")).Items);
        StaleClick.Click(cut, () => cut.Find("button.send-comment"));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".comment-error")), Wait.Limit);
        Decide(cut);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".verdict-error")), Wait.Limit);
        Assert.Equal("o2", shown.Find(key)!.OwnVerdictId);
        Assert.Equal(2, new FileOutboxStore(net.FolderOf("Bob")).Items.Count);
    }

    // AC-10: "Send again" of one program sends the answer the other one saved, once more.
    [Fact]
    public async Task SendAgainSendsTheAnswerOfTheOther()
    {
        string key = await AskAsync();
        Assert.Null(other.GiveVerdict(key, "o1", "First."));
        shown.Service.SyncFolder();
        IRenderedComponent<RequestPage> cut = Render(shown, key);

        StaleClick.Click(cut, () => cut.Find("button.resend-verdict"));

        cut.WaitForAssertion(
            () => Assert.Equal(2, new FileOutboxStore(net.FolderOf("Bob")).Items.Count), Wait.Limit);
        Assert.Empty(cut.FindAll(".verdict-error, .answered-elsewhere"));
        await Network.PollAsync(shown, alice);
        Assert.Equal("o1", alice.Find(key)!.DecidedId);
        Assert.Equal("First.", Assert.Single(alice.Find(key)!.DecidedBy).Reason);
    }

    // AC-17: the banner names the file that cannot be read, in both languages, and goes once it can be read again.
    [Theory]
    [InlineData("requests.json", ".request-file-banner", false)]
    [InlineData("requests.json", ".request-file-banner", true)]
    [InlineData("outbox.json", ".outbox-file-banner", false)]
    [InlineData("outbox.json", ".outbox-file-banner", true)]
    [InlineData("commit.json", ".commit-file-banner", false)]
    [InlineData("commit.json", ".commit-file-banner", true)]
    public async Task TheBannerNamesTheUnreadableFile(string name, string selector, bool german)
    {
        if (german)
        {
            Assert.Null(shown.SetLanguage(VerdictSettings.LanguageGerman));
        }

        string key = await AskAsync();
        Assert.Null(shown.Comment(key, "Fine."));
        BunitContext context = pages.For(shown);
        context.Services.AddSingleton(new StartResult(shown, null));
        IRenderedComponent<App> cut = context.Render<App>();
        Assert.Empty(cut.FindAll(".peer-file-banner"));
        string path = Path.Combine(net.FolderOf("Bob"), name);
        bool commit = name == "commit.json";
        byte[] good = commit ? [] : File.ReadAllBytes(path);
        File.Delete(path);
        if (commit)
        {
            KeyStore.CreateOwnerOnly(path, "{"u8.ToArray());
        }

        await shown.PollOnceAsync(CancellationToken.None);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".peer-file-banner")), Wait.Limit);
        IElement banner = cut.Find(selector);
        Assert.Equal(BannerText(name, german), banner.TextContent);
        Assert.Equal("alert", banner.GetAttribute("role"));
        Assert.Equal(commit, File.Exists(path));

        File.Delete(path);
        if (!commit)
        {
            KeyStore.CreateOwnerOnly(path, good);
        }

        await shown.PollOnceAsync(CancellationToken.None);

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".peer-file-banner")), Wait.Limit);
    }

    private static string BannerText(string name, bool german)
    {
        if (name == "commit.json")
        {
            return german
                ? "Ein unterbrochener Speichervorgang kann nicht gelesen werden, daher wird nichts gespeichert und "
                    + "keine neue Post empfangen. Prüfen Sie die Datei commit.json im Datenordner."
                : "An interrupted save can't be read, so nothing is saved and new mail isn't received. Check the file "
                    + "commit.json in the data folder.";
        }

        if (german)
        {
            string start = name == "requests.json"
                ? "Ihre Anfragen können"
                : "Ihre nicht gesendeten Nachrichten können";
            return start + " nicht gelesen werden, daher wird nichts gespeichert und keine neue Post empfangen. "
                + "Prüfen Sie den Datenordner oder stellen Sie " + name + " wieder her.";
        }

        return (name == "requests.json" ? "Your requests" : "Your unsent messages")
            + " can't be read, so nothing is saved and new mail isn't received. Check the data folder or restore "
            + name + ".";
    }

    /// <summary>Nothing drawn, but the empty status paragraph is there for the screen reader.</summary>
    private static void AssertNoNotice(IRenderedComponent<RequestPage> cut)
    {
        Assert.Empty(cut.FindAll(".answered-elsewhere"));
        IElement status = Assert.Single(cut.FindAll(".visually-hidden > .answered-elsewhere-text[role=status]"));
        Assert.Equal("", status.TextContent);
    }

    private static void AssertNotice(IRenderedComponent<RequestPage> cut, string text, string reason, string comment)
    {
        cut.WaitForAssertion(() => Assert.Equal(text, cut.Find(".answered-elsewhere-text").TextContent), Wait.Limit);
        Assert.Equal("status", cut.Find(".answered-elsewhere-text").GetAttribute("role"));
        Assert.Equal(reason, cut.Find("p.unsent-reason").TextContent);
        Assert.Equal(comment, cut.Find("p.unsent-comment").TextContent);
    }

    private static void Choose(IRenderedComponent<RequestPage> cut, string option)
    {
        StaleClick.Change(cut, () => cut.Find($".option[data-id={option}] input.option-radio"), "true");
    }

    private static void Decide(IRenderedComponent<RequestPage> cut)
    {
        StaleClick.Click(cut, () => cut.Find("button.give-verdict"));
    }

    private IRenderedComponent<RequestPage> Render(VerdictApp app, string key)
    {
        return pages.Render<RequestPage>(app, p => p.Add(x => x.Key, key));
    }

    private ProposeDraft Draft()
    {
        ProposeDraft draft = new() { Question = "Which database?", Rule = DecisionRule.SingleOwner };
        draft.Options[0].Title = "SQLite";
        draft.Options[1].Title = "Postgres";
        draft.Deciders.Add(shown.OwnId);
        return draft;
    }

    /// <summary>Alice asks; both programs of Bob hold the request.</summary>
    private async Task<string> AskAsync()
    {
        (string? key, string? error) = alice.Send(Draft());
        Assert.Null(error);
        await Network.PollAsync(alice, shown);
        other.Service.SyncFolder();
        Assert.NotNull(other.Find(key!));
        return key!;
    }
}
