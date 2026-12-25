using System.Diagnostics;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Verdict.Core;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 826 AC-2, AC-12 to AC-14: the suggest controls on a participant's Request page, the proposer's
/// Suggestions section, the arguments-changed notice, cleaned peer text and the German texts. A proposes (SQLite:
/// small, no server / one writer; Postgres: many writers / a server to run), B decides, C is consulted.</summary>
public sealed class SuggestionPageTests : IDisposable
{
    private readonly Trio trio = new();
    private readonly Pages pages = new();

    public void Dispose()
    {
        pages.Dispose();
        trio.Dispose();
    }

    /// <summary>The nine changes: the control (in the slot of option 0 or 1, the n-th match), the text typed (null
    /// for none) and what the stored suggestion then holds.</summary>
    public static TheoryData<string, string, int, int, string?> Controls => new()
    {
        { nameof(SuggestionChange.AddOption), "button.suggest-add-option", -1, 0, "MySQL" },
        { nameof(SuggestionChange.DropOption), "button.suggest-drop", 1, 0, null },
        { nameof(SuggestionChange.RenameOption), "button.suggest-rename", 0, 0, "SQLite 3" },
        { nameof(SuggestionChange.AddPro), "button.suggest-add-pro", 0, 0, "fast" },
        { nameof(SuggestionChange.AddCon), "button.suggest-add-con", 1, 0, "costly" },
        { nameof(SuggestionChange.DropPro), "button.suggest-drop-pro", 0, 1, null },
        { nameof(SuggestionChange.DropCon), "button.suggest-drop-con", 0, 0, null },
        { nameof(SuggestionChange.ChangePro), "button.suggest-change-pro", 1, 0, "many readers" },
        { nameof(SuggestionChange.ChangeCon), "button.suggest-change-con", 1, 0, "a server" },
    };

    // AC-2, AC-12: the consulted person sends each change through its control and inline form (with a reason);
    // the page has no select, and the suggestion is listed as Waiting under Your suggestions.
    [Theory]
    [MemberData(nameof(Controls))]
    public async Task Participant_SendsEachChange(string name, string control, int slot, int nth, string? text)
    {
        SuggestionChange change = Enum.Parse<SuggestionChange>(name);
        string key = await trio.AskAsync();
        IRenderedComponent<RequestPage> cut = Render(trio.C, key);
        Assert.Equal(2, cut.FindAll(".option-slot").Count);
        Assert.Empty(cut.FindAll("select"));
        Assert.Empty(cut.FindAll("section.own-suggestions"));
        Click(cut, () => (slot < 0 ? cut.Find(".suggest-new-option") : cut.FindAll(".option-slot")[slot]).QuerySelectorAll(control)[nth]);
        cut.WaitForAssertion(() => Assert.Equal("group", cut.Find(".suggest-form").GetAttribute("role")), Wait.Limit);
        if (change is SuggestionChange.RenameOption)
        {
            cut.WaitForAssertion(
                () => Assert.Equal("SQLite", cut.Find(".suggest-form input.suggest-text").GetAttribute("value")),
                Wait.Limit);
        }

        if (text is not null)
        {
            Change(cut, () => cut.Find(".suggest-form input.suggest-text"), text);
        }
        else
        {
            Assert.Empty(cut.FindAll(".suggest-form input.suggest-text"));
        }

        if (change is SuggestionChange.AddOption)
        {
            Change(cut, () => cut.Find(".suggest-form textarea.suggest-pros"), "known\nfree");
        }

        Change(cut, () => cut.Find(".suggest-form input.suggest-reason"), "because");
        Assert.Empty(cut.FindAll("select"));
        Click(cut, () => cut.Find("button.send-suggestion"));

        cut.WaitForAssertion(
            () =>
            {
                Assert.Single(cut.FindAll("li.own-suggestion"));
                Assert.Empty(cut.FindAll(".suggest-form"));
                Assert.Equal("Waiting", cut.Find("li.own-suggestion .suggestion-status").TextContent);
                Assert.Equal("Your suggestions", cut.Find("section.own-suggestions h2").TextContent);
            },
            Wait.Limit);
        SuggestionView stored = Assert.Single(trio.C.Find(key)!.Suggestions);
        Assert.Equal((change, "because"), (stored.Change, stored.Reason));
        Assert.Equal(text, stored.Text);
        if (change is SuggestionChange.AddOption)
        {
            Assert.Equal(["known", "free"], stored.Pros);
        }

        Assert.Equal(1, trio.C.Undelivered);
    }

    // AC-12: every card has Rename, Drop, Add pro and Add con, every pro and con has Change and Drop, below the
    // cards is Suggest an option; the proposer's own page has none of them.
    [Fact]
    public async Task Participant_HasEveryControl_ProposerNone()
    {
        string key = await trio.AskAsync();
        IRenderedComponent<RequestPage> cut = Render(trio.B, key);

        foreach (IElement slot in cut.FindAll(".option-slot"))
        {
            Assert.Equal(
                ["Rename", "Drop", "Add pro", "Add con"],
                slot.QuerySelectorAll(".suggest-actions button").Select(button => button.TextContent));
            foreach (IElement argument in slot.QuerySelectorAll("li.suggest-argument"))
            {
                Assert.Equal(
                    ["Change", "Drop"], argument.QuerySelectorAll("button").Select(button => button.TextContent));
            }
        }

        Assert.Equal(3, cut.FindAll(".option-slot")[0].QuerySelectorAll("li.suggest-argument").Length);
        Assert.Equal(
            "Suggest renaming SQLite", cut.Find(".option-slot button.suggest-rename").GetAttribute("aria-label"));
        Assert.Equal("Suggest an option", cut.Find("button.suggest-add-option").TextContent);

        IRenderedComponent<RequestPage> atA = Render(trio.A, key);
        Assert.Empty(atA.FindAll(".option-slot"));
        Assert.Empty(atA.FindAll(".suggest-tools"));
        Assert.Empty(atA.FindAll("button.suggest-add-option"));
        Assert.Empty(atA.FindAll("section.suggestions"));
    }

    // AC-5, AC-12: a blank text is refused with the model's text (role=alert) and the form stays open.
    [Fact]
    public async Task Participant_BlankText_RefusedFormKept()
    {
        string key = await trio.AskAsync();
        IRenderedComponent<RequestPage> cut = Render(trio.C, key);
        Click(cut, () => cut.Find(".option-slot button.suggest-add-pro"));
        Click(cut, () => cut.Find("button.send-suggestion"));

        cut.WaitForAssertion(
            () =>
            {
                Assert.Single(cut.FindAll("p.suggest-error"));
                Assert.Equal("alert", cut.Find("p.suggest-error").GetAttribute("role"));
                Assert.Equal("A suggestion needs text.", cut.Find("p.suggest-error").TextContent);
                Assert.Single(cut.FindAll(".suggest-form"));
            },
            Wait.Limit);
        Assert.Empty(trio.C.Find(key)!.Suggestions);

        Click(cut, () => cut.Find("button.cancel-suggestion"));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".suggest-form")), Wait.Limit);
    }

    // AC-2, AC-13: the proposer sees each suggestion with its author, verified mark, change line and reason; an
    // acceptable one has Accept and Reject; one that would leave a single option has Accept disabled with the
    // refusal (role=status). Accept applies it; Reject with a note records the note.
    [Fact]
    public async Task Proposer_AcceptsAndRejects()
    {
        string key = await trio.AskAsync();
        Assert.Null(trio.C.Suggest(key, new SuggestionDraft
        {
            Change = SuggestionChange.AddPro, OptionId = "o1", Text = "fast", Reason = "Benchmarks.",
        }));
        Assert.Null(trio.B.Suggest(key, new SuggestionDraft
        {
            Change = SuggestionChange.DropOption, OptionId = "o2", Old = "Postgres",
        }));
        await Network.PollAsync(trio.C, trio.B, trio.A);
        Assert.Null(trio.A.MarkVerified(trio.C.OwnId));

        IRenderedComponent<RequestPage> cut = Render(trio.A, key);
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("article.suggestion").Count), Wait.Limit);
        Assert.Equal("Suggestions", cut.Find("section.suggestions h2").TextContent);
        IElement carol = Article(cut, "Carol");
        Assert.NotNull(carol.QuerySelector(".verified"));
        Assert.Equal("Add the pro “fast” to “SQLite”", carol.QuerySelector(".change-line")!.TextContent);
        Assert.Equal("Reason: Benchmarks.", carol.QuerySelector(".suggestion-reason")!.TextContent);
        Assert.False(carol.QuerySelector("button.accept-suggestion")!.HasAttribute("disabled"));
        Assert.Equal("Accept", carol.QuerySelector("button.accept-suggestion")!.TextContent);
        Assert.Equal("Reject", carol.QuerySelector("button.reject-suggestion")!.TextContent);
        Assert.Null(carol.QuerySelector(".suggestion-refusal"));
        IElement bob = Article(cut, "Bob");
        Assert.True(bob.QuerySelector("button.accept-suggestion")!.HasAttribute("disabled"));
        IElement refusal = bob.QuerySelector("p.suggestion-refusal")!;
        Assert.Equal("status", refusal.GetAttribute("role"));
        Assert.Equal("A request needs at least two options.", refusal.QuerySelector("span")!.TextContent);

        Click(cut, () => Article(cut, "Carol").QuerySelector("button.accept-suggestion"));
        cut.WaitForAssertion(
            () => Assert.Equal("Accepted", Article(cut, "Carol").QuerySelector(".suggestion-status")!.TextContent),
            Wait.Limit);
        Assert.Equal(["small", "no server", "fast"], trio.A.Find(key)!.Options[0].Pros);

        Change(cut, () => Article(cut, "Bob").QuerySelector("input.suggestion-note"), "We need both.");
        Click(cut, () => Article(cut, "Bob").QuerySelector("button.reject-suggestion"));
        cut.WaitForAssertion(
            () => Assert.Equal("Rejected", Article(cut, "Bob").QuerySelector(".suggestion-status")!.TextContent),
            Wait.Limit);
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal(
                    "Note: We need both.", Article(cut, "Bob").QuerySelector(".suggestion-note-text")!.TextContent);
                Assert.Empty(cut.FindAll("button.accept-suggestion"));
                Assert.Empty(cut.FindAll("p.suggestion-error"));
            },
            Wait.Limit);

        await Network.PollAsync(trio.A, trio.B, trio.C);
        IRenderedComponent<RequestPage> atB = Render(trio.B, key);
        Assert.Equal("Rejected", atB.Find("li.own-suggestion .suggestion-status").TextContent);
        Assert.Equal("Note: We need both.", atB.Find("li.own-suggestion .suggestion-note-text").TextContent);
    }

    // AC-13: an answer that cannot be saved shows its refusal (role=alert) on that suggestion.
    [Fact]
    public async Task Proposer_AnswerRefused_ShowsAlert()
    {
        string key = await trio.AskAsync();
        Assert.Null(trio.C.Suggest(
            key, new SuggestionDraft { Change = SuggestionChange.AddCon, OptionId = "o1", Text = "slow" }));
        await Network.PollAsync(trio.C, trio.A);
        IRenderedComponent<RequestPage> cut = Render(trio.A, key);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("article.suggestion")), Wait.Limit);
        string blocker = Path.Combine(trio.Net.FolderOf("Alice"), RequestStore.FileName + ".new");
        Directory.CreateDirectory(blocker);

        Click(cut, () => cut.Find("button.accept-suggestion"));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("p.suggestion-error")), Wait.Limit);
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("alert", cut.Find("p.suggestion-error").GetAttribute("role"));
                Assert.Equal(VerdictApp.SaveFailed, cut.Find("p.suggestion-error").TextContent);
            },
            Wait.Limit);
        Directory.Delete(blocker);
        Assert.Equal(SuggestionStatus.Pending, Assert.Single(trio.A.Find(key)!.Suggestions).Status);
    }

    // AC-13: peer text in a suggestion (title, argument, reason, note) is shown cleaned: no bidi override reaches
    // the page.
    [Fact]
    public async Task PeerText_Cleaned()
    {
        string key = await trio.AskAsync();
        const string Evil = "fast\u202Eevil";
        Assert.Null(trio.C.Suggest(key, new SuggestionDraft
        {
            Change = SuggestionChange.AddOption, Text = "My\u202ESQL", Pros = Evil, Reason = "why\u202Enot",
        }));
        await Network.PollAsync(trio.C, trio.A);

        IRenderedComponent<RequestPage> cut = Render(trio.A, key);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("article.suggestion")), Wait.Limit);
        IElement article = cut.Find("article.suggestion");

        Assert.DoesNotContain('\u202E', article.TextContent);
        Assert.Contains(SafeText.OneLine("My\u202ESQL"), article.QuerySelector(".change-line")!.TextContent);
        Assert.Equal(
            "Reason: " + SafeText.Clean("why\u202Enot"), article.QuerySelector(".suggestion-reason")!.TextContent);
        Assert.Contains(SafeText.Clean(Evil), article.TextContent);

        string id = Assert.Single(trio.A.Find(key)!.Suggestions).Id;
        Assert.Null(trio.A.RejectSuggestion(key, id, "no\u202Ethanks"));
        await Network.PollAsync(trio.A, trio.C);
        IRenderedComponent<RequestPage> atC = Render(trio.C, key);
        Assert.DoesNotContain('\u202E', atC.Find("section.own-suggestions").TextContent);
        Assert.Equal(
            "Note: " + SafeText.Clean("no\u202Ethanks"),
            atC.Find("li.own-suggestion .suggestion-note-text").TextContent);
    }

    // AC-12: after an accepted pro change the participants see "The proposer changed the arguments on <date>."
    // (role=status); the proposer does not.
    [Fact]
    public async Task ArgumentsChanged_NoticeOnParticipants()
    {
        string key = await trio.AskAsync();
        Assert.Null(trio.B.Suggest(key, new SuggestionDraft
        {
            Change = SuggestionChange.DropCon, OptionId = "o2", Index = 0, Old = "a server to run",
        }));
        await Network.PollAsync(trio.B, trio.A);
        DateTimeOffset at = trio.Net.Clock.GetUtcNow();
        Assert.Null(trio.A.AcceptSuggestion(key, Assert.Single(trio.A.Find(key)!.Suggestions).Id));
        await Network.PollAsync(trio.A, trio.B, trio.C);

        foreach (VerdictApp app in new[] { trio.B, trio.C })
        {
            IRenderedComponent<RequestPage> cut = Render(app, key);
            IElement notice = cut.Find("p.arguments-changed");
            Assert.Equal("status", notice.GetAttribute("role"));
            Assert.Equal(
                $"The proposer changed the arguments on {app.Texts.Date(at, app.Time)}.", notice.TextContent);
        }

        Assert.Empty(Render(trio.A, key).FindAll("p.arguments-changed"));
        Assert.Equal("Accepted", Render(trio.B, key).Find("li.own-suggestion .suggestion-status").TextContent);
    }

    // AC-14: in German the participant's controls, own list and notice and the proposer's section show the German
    // texts.
    [Fact]
    public async Task German_Texts()
    {
        foreach (VerdictApp app in new[] { trio.A, trio.B })
        {
            Assert.Null(app.SetLanguage(VerdictSettings.LanguageGerman));
        }

        string key = await trio.AskAsync();
        IRenderedComponent<RequestPage> atB = Render(trio.B, key);
        Assert.Equal(
            ["Umbenennen", "Entfernen", "Pro hinzufügen", "Contra hinzufügen"],
            atB.FindAll(".option-slot")[0].QuerySelectorAll(".suggest-actions button").Select(b => b.TextContent));
        Assert.Equal("Ändern", atB.Find("li.suggest-argument button").TextContent);
        Assert.Equal("Option vorschlagen", atB.Find("button.suggest-add-option").TextContent);
        Click(atB, () => atB.Find(".option-slot button.suggest-rename"));
        atB.WaitForAssertion(
            () => Assert.Equal("Vorschlag senden", atB.Find("button.send-suggestion").TextContent), Wait.Limit);
        Change(atB, () => atB.Find(".suggest-form input.suggest-text"), "SQLite 3");
        Click(atB, () => atB.Find("button.send-suggestion"));
        atB.WaitForAssertion(() => Assert.Single(atB.FindAll("li.own-suggestion")), Wait.Limit);
        Assert.Equal("Ihre Vorschläge", atB.Find("section.own-suggestions h2").TextContent);
        Assert.Equal("Wartet", atB.Find("li.own-suggestion .suggestion-status").TextContent);
        Assert.Equal("„SQLite“ in „SQLite 3“ umbenennen", atB.Find("li.own-suggestion .change-line").TextContent);

        await Network.PollAsync(trio.B, trio.A);
        IRenderedComponent<RequestPage> atA = Render(trio.A, key);
        atA.WaitForAssertion(() => Assert.Single(atA.FindAll("article.suggestion")), Wait.Limit);
        Assert.Equal("Vorschläge", atA.Find("section.suggestions h2").TextContent);
        Assert.Equal("Annehmen", atA.Find("button.accept-suggestion").TextContent);
        Assert.Equal("Ablehnen", atA.Find("button.reject-suggestion").TextContent);
        Click(atA, () => atA.Find("button.reject-suggestion"));
        atA.WaitForAssertion(
            () => Assert.Equal("Abgelehnt", atA.Find("article.suggestion .suggestion-status").TextContent), Wait.Limit);

        Assert.Null(trio.B.Suggest(
            key, new SuggestionDraft { Change = SuggestionChange.AddPro, OptionId = "o2", Text = "x" }));
        await Network.PollAsync(trio.B, trio.A);
        DateTimeOffset at = trio.Net.Clock.GetUtcNow();
        Assert.Null(trio.A.AcceptSuggestion(key, trio.A.Find(key)!.Suggestions[^1].Id));
        await Network.PollAsync(trio.A, trio.B);
        Assert.Equal(
            $"Die vorschlagende Person hat die Argumente am {trio.B.Texts.Date(at, trio.B.Time)} geändert.",
            Render(trio.B, key).Find("p.arguments-changed").TextContent);
    }

    // Job 968 AC-3: each control's form gets focus on its first field: the text field, or the reason for a drop.
    [Theory]
    [MemberData(nameof(Controls))]
    public async Task Participant_OpenForm_FocusesFirstField(
        string name, string control, int slot, int nth, string? text)
    {
        string key = await trio.AskAsync();
        BunitContext context = pages.For(trio.C);
        IRenderedComponent<RequestPage> cut = context.Render<RequestPage>(p => p.Add(x => x.Key, key));
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("article.request-detail")), Wait.Limit);
        int before = FocusCalls(context).Count;

        Click(cut, () => (slot < 0 ? cut.Find(".suggest-new-option") : cut.FindAll(".option-slot")[slot])
            .QuerySelectorAll(control)[nth]);

        cut.WaitForAssertion(() => Assert.Equal(before + 1, FocusCalls(context).Count), Wait.Limit);
        string first = text is null ? ".suggest-form input.suggest-reason" : ".suggest-form input.suggest-text";
        Assert.Equal(name.StartsWith("Drop", StringComparison.Ordinal), text is null);
        Assert.Equal(
            cut.Find(first).GetAttribute("blazor:elementreference"),
            FocusCalls(context)[^1].Arguments[0] is ElementReference reference ? reference.Id : null);
    }

    // Job 968 AC-3, AC-7: a successful Accept or Reject is announced in the polite live region, naming the
    // suggestion by its change line, in English and German; the region is in the DOM and empty before.
    [Theory]
    [InlineData("en", "Suggestion accepted: ", "Suggestion rejected: ")]
    [InlineData("de", "Vorschlag angenommen: ", "Vorschlag abgelehnt: ")]
    public async Task Proposer_AcceptAndReject_Announced(string language, string accepted, string rejected)
    {
        if (language == "de")
        {
            Assert.Null(trio.A.SetLanguage(VerdictSettings.LanguageGerman));
        }

        string key = await trio.AskAsync();
        Assert.Null(trio.C.Suggest(
            key, new SuggestionDraft { Change = SuggestionChange.AddPro, OptionId = "o1", Text = "fast" }));
        Assert.Null(trio.B.Suggest(
            key, new SuggestionDraft { Change = SuggestionChange.AddCon, OptionId = "o1", Text = "slow" }));
        await Network.PollAsync(trio.C, trio.B, trio.A);
        IRenderedComponent<RequestPage> cut = Render(trio.A, key);
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("article.suggestion").Count), Wait.Limit);
        IElement live = cut.Find("div.suggestion-live");
        Assert.Equal("polite", live.GetAttribute("aria-live"));
        Assert.Equal("", live.TextContent);
        string carolLine = Article(cut, "Carol").QuerySelector(".change-line")!.TextContent;
        string bobLine = Article(cut, "Bob").QuerySelector(".change-line")!.TextContent;
        if (language == "en")
        {
            Assert.Equal("Add the pro “fast” to “SQLite”", carolLine);
        }

        Click(cut, () => Article(cut, "Carol").QuerySelector("button.accept-suggestion"));
        cut.WaitForAssertion(
            () => Assert.Equal(accepted + carolLine, cut.Find("div.suggestion-live").TextContent), Wait.Limit);

        Click(cut, () => Article(cut, "Bob").QuerySelector("button.reject-suggestion"));
        cut.WaitForAssertion(
            () => Assert.Equal(rejected + bobLine, cut.Find("div.suggestion-live").TextContent), Wait.Limit);
        Assert.Empty(cut.FindAll("p.suggestion-error"));
    }

    // Job 968 AC-7: a refused answer announces nothing and keeps its role=alert error.
    [Fact]
    public async Task Proposer_AnswerRefused_AnnouncesNothing()
    {
        string key = await trio.AskAsync();
        Assert.Null(trio.C.Suggest(
            key, new SuggestionDraft { Change = SuggestionChange.AddCon, OptionId = "o1", Text = "slow" }));
        await Network.PollAsync(trio.C, trio.A);
        IRenderedComponent<RequestPage> cut = Render(trio.A, key);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("article.suggestion")), Wait.Limit);
        string blocker = Path.Combine(trio.Net.FolderOf("Alice"), RequestStore.FileName + ".new");
        Directory.CreateDirectory(blocker);

        Click(cut, () => cut.Find("button.accept-suggestion"));
        cut.WaitForAssertion(
            () => Assert.Equal(VerdictApp.SaveFailed, cut.Find("p.suggestion-error").TextContent), Wait.Limit);
        Assert.Equal("alert", cut.Find("p.suggestion-error").GetAttribute("role"));
        Assert.Equal("", cut.Find("div.suggestion-live").TextContent);

        Click(cut, () => cut.Find("button.reject-suggestion"));
        cut.WaitForAssertion(
            () => Assert.Equal(VerdictApp.SaveFailed, cut.Find("p.suggestion-error").TextContent), Wait.Limit);
        Assert.Equal("", cut.Find("div.suggestion-live").TextContent);
        Directory.Delete(blocker);
    }

    // Job 968 AC-8: peer text in the announcement is cleaned with SafeText and shown as text, never as markup.
    [Fact]
    public async Task Proposer_Announcement_PeerTextCleanedNoMarkup()
    {
        string key = await trio.AskAsync();
        const string Title = "<b>My</b>\u202ESQL";
        Assert.Null(trio.C.Suggest(key, new SuggestionDraft { Change = SuggestionChange.AddOption, Text = Title }));
        await Network.PollAsync(trio.C, trio.A);
        IRenderedComponent<RequestPage> cut = Render(trio.A, key);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("article.suggestion")), Wait.Limit);

        Click(cut, () => cut.Find("button.accept-suggestion"));

        cut.WaitForAssertion(
            () => Assert.StartsWith(
                "Suggestion accepted: ", cut.Find("div.suggestion-live").TextContent, StringComparison.Ordinal),
            Wait.Limit);
        IElement live = cut.Find("div.suggestion-live");
        Assert.Equal("Suggestion accepted: Add the option “" + SafeText.OneLine(Title) + "”", live.TextContent);
        Assert.DoesNotContain('\u202E', live.TextContent);
        Assert.Empty(live.Children);
    }

    private static List<JSRuntimeInvocation> FocusCalls(BunitContext context)
    {
        return context.JSInterop.Invocations.Where(call => call.Identifier.EndsWith("focus")).ToList();
    }

    private IRenderedComponent<RequestPage> Render(VerdictApp app, string key)
    {
        IRenderedComponent<RequestPage> cut = pages.Render<RequestPage>(app, p => p.Add(x => x.Key, key));
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("article.request-detail")), Wait.Limit);
        return cut;
    }

    private static IElement Article(IRenderedComponent<RequestPage> cut, string author)
    {
        return cut.FindAll("article.suggestion")
            .Single(article => article.QuerySelector(".suggestion-author")!.TextContent == author);
    }

    // Finds the element and acts on it in one step on the renderer's dispatcher, so no render replaces it in
    // between; a stale handler (directly or wrapped) retries until the limit, any other exception is thrown.
    private static void Act(IRenderedComponent<IComponent> cut, Func<IElement?> find, Action<IElement> act)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                cut.WaitForAssertion(() => Assert.NotNull(find()), Wait.Limit);
                cut.InvokeAsync(() => act(find()!)).GetAwaiter().GetResult();
                return;
            }
            catch (Exception exception) when (IsStaleHandler(exception) && watch.Elapsed < Wait.Limit)
            {
            }
        }
    }

    private static void Click(IRenderedComponent<IComponent> cut, Func<IElement?> find)
    {
        Act(cut, find, element => element.Click());
    }

    private static void Change(IRenderedComponent<IComponent> cut, Func<IElement?> find, string value)
    {
        Act(cut, find, element => element.Change(value));
    }

    private static bool IsStaleHandler(Exception? exception)
    {
        for (Exception? current = exception; current != null; current = current.InnerException)
        {
            if (current is Bunit.Rendering.UnknownEventHandlerIdException)
            {
                return true;
            }

            if (current is AggregateException aggregate && aggregate.InnerExceptions.Any(IsStaleHandler))
            {
                return true;
            }
        }

        return false;
    }
}
