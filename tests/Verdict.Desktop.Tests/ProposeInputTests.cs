using System.Reflection;
using AngleSharp.Dom;
using Bunit;
using Verdict.Core;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 740: the free-text fields of the Propose page update the draft, the preview and the Send check on
/// each <c>input</c> event, with no <c>change</c> or blur.</summary>
public sealed class ProposeInputTests : IDisposable
{
    // Job 758, AC-1: the texts DecisionRequest.FindOpenFailure returns that a Propose draft can reach, by case.
    private static readonly Dictionary<string, string> OpenFailures = new(StringComparer.Ordinal)
    {
        ["question"] = "The question is blank.",
        ["options"] = "A request needs at least two options.",
        ["title"] = "Every option needs a title.",
        ["titles"] = "Option titles must be unique.",
        ["decider"] = "A request needs at least one decider.",
        ["deciders"] = "Deciders must be unique.",
        ["both"] = "No one can be both decider and consulted.",
        ["one"] = "This rule needs exactly one decider.",
        ["consulted"] = "Consult-then-owner needs at least one consulted person.",
        ["deadline"] = "The deadline must be in the future.",
    };

    // The one text of FindOpenFailure no Propose draft reaches: VerdictApp takes the recommendation from the
    // draft's own options, so it always names one of them.
    private const string RecommendationFailure = "The recommendation is not one of the options.";

    private readonly Solo solo = new();
    private readonly Pages pages = new();

    public void Dispose()
    {
        pages.Dispose();
        solo.Dispose();
    }

    // AC-1: an input event on the question shows in the preview at once.
    [Fact]
    public void Question_Input_UpdatesPreview()
    {
        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(solo.App);

        cut.Find("input.question").Input("Which editor?");

        Assert.Equal("Which editor?", cut.Find("h3.preview-question").TextContent);
    }

    // AC-2: option title, pros and cons show in the preview after input only.
    [Fact]
    public void OptionFields_Input_UpdatePreview()
    {
        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(solo.App);

        cut.FindAll("input.option-title")[0].Input("Vim");
        cut.FindAll("textarea.option-pros")[0].Input("Fast");
        cut.FindAll("textarea.option-cons")[0].Input("Steep");

        IElement preview = cut.FindAll("div.preview-option")[0];
        Assert.Contains("Vim", preview.QuerySelector("span.preview-title")!.TextContent, StringComparison.Ordinal);
        Assert.Equal("+ Fast", preview.QuerySelector("div.preview-pro")!.TextContent);
        Assert.Equal("\u2212 Steep", preview.QuerySelector("div.preview-con")!.TextContent);

        // Job 760, AC-5: the joined line follows an input event alone, with no change event.
        cut.FindAll("textarea.option-pros")[0].Input("a\nb");

        preview = cut.FindAll("div.preview-option")[0];
        Assert.Equal("+ a, b", Assert.Single(preview.QuerySelectorAll("div.preview-pro")).TextContent);
    }

    // AC-2: context is not in the preview; its value survives a re-render caused by another input.
    [Fact]
    public void Context_Input_IsKeptAcrossRender()
    {
        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(solo.App);

        cut.Find("textarea.context").Input("Because of reasons");
        cut.Find("input.question").Input("Which editor?");

        Assert.Equal("Because of reasons", cut.Find("textarea.context").GetAttribute("value"));
    }

    public static TheoryData<string, string> OpenFailureCases()
    {
        TheoryData<string, string> cases = [];
        foreach (string failure in OpenFailures.Keys)
        {
            cases.Add(failure, VerdictSettings.LanguageGerman);
            cases.Add(failure, VerdictSettings.LanguageEnglish);
        }

        return cases;
    }

    // Job 758, AC-1: each draft check shows in span.check (role=status) in the app's language and disables Send;
    // CheckDraft itself keeps the English text. The clock is the harness's fake one, and nothing is sent.
    [Theory]
    [MemberData(nameof(OpenFailureCases))]
    public void DraftCheck_ShowsInTheLanguage(string failure, string language)
    {
        string english = OpenFailures[failure];
        Assert.Null(solo.App.SetLanguage(language));
        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(solo.App);
        ProposeDraft draft = DraftOf(cut);
        draft.Question = "Which editor?";
        draft.Options[0].Title = "Vim";
        draft.Options[1].Title = "Emacs";
        draft.Deciders.Add(solo.App.OwnId);
        cut.Render();
        Assert.Empty(cut.FindAll("span.check"));
        Assert.False(cut.Find("button.send").HasAttribute("disabled"));

        switch (failure)
        {
            case "question":
                draft.Question = " ";
                break;
            case "options":
                draft.Options.RemoveAt(1);
                break;
            case "title":
                draft.Options[1].Title = "";
                break;
            case "titles":
                draft.Options[1].Title = "vim";
                break;
            case "decider":
                draft.Deciders.Clear();
                break;
            case "deciders":
                draft.Deciders.Add(solo.App.OwnId);
                break;
            case "both":
                draft.Consulted.Add(solo.App.OwnId);
                break;
            case "one":
                draft.Deciders.Add("someone-else");
                break;
            case "consulted":
                draft.Rule = DecisionRule.ConsultThenOwner;
                break;
            default:
                Assert.Equal("deadline", failure);
                // The day before the fake clock's instant (Network.Start, local zone UTC).
                cut.Find("input.deadline").Change("2026-03-01T09:00");
                break;
        }

        cut.Render();

        IElement check = cut.Find("span.check");
        bool german = language == VerdictSettings.LanguageGerman;
        Assert.Equal("status", check.GetAttribute("role"));
        Assert.Equal(german ? LocalisationTests.Resx("Fixed.de.resx")[english] : english, check.TextContent);
        Assert.Equal(german, check.TextContent != english);
        Assert.True(cut.Find("button.send").HasAttribute("disabled"));
        Assert.Equal(english, solo.App.CheckDraft(draft));
        Assert.Empty(solo.App.Sent);
        Assert.Equal(0, solo.Handler.Calls);
    }

    // Job 758, AC-1: "The question is blank." reads "Die Frage ist leer." on a fresh Propose page in German.
    [Fact]
    public void BlankQuestion_ShowsInGerman()
    {
        Assert.Null(solo.App.SetLanguage(VerdictSettings.LanguageGerman));

        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(solo.App);

        Assert.Equal("Die Frage ist leer.", cut.Find("span.check").TextContent);
        Assert.Equal("status", cut.Find("span.check").GetAttribute("role"));
        Assert.True(cut.Find("button.send").HasAttribute("disabled"));
    }

    // Job 758, AC-1: the cases above and the recommendation text are exactly the 11 texts FindOpenFailure returns
    // (read from Core's source). No draft reaches the recommendation text (CheckDraft maps any index to an option of
    // the draft or to none), so it is checked on the model: Open refuses with it, and Texts.Fixed has it in German.
    [Fact]
    public void DraftChecks_CoverEveryOpenFailure()
    {
        string source = File.ReadAllText(
            Path.Combine(LocalisationTests.RepoRoot(), "src", "Verdict.Core", "DecisionRequest.cs"));
        int start = source.IndexOf("private string? FindOpenFailure(", StringComparison.Ordinal);
        Assert.True(start >= 0, "FindOpenFailure was not found");
        int end = source.IndexOf("return null;", start, StringComparison.Ordinal);
        // The option checks live in FindOptionsFailure, which FindOpenFailure and accepting a suggestion share.
        int optionsStart = source.IndexOf("private static string? FindOptionsFailure(", StringComparison.Ordinal);
        Assert.True(optionsStart >= 0, "FindOptionsFailure was not found");
        int optionsEnd = source.IndexOf("return null;", optionsStart, StringComparison.Ordinal);
        List<string> returned =
        [
            .. LocalisationTests.FixedSentences(source[start..end]),
            .. LocalisationTests.FixedSentences(source[optionsStart..optionsEnd]),
        ];
        Dictionary<string, string> german = LocalisationTests.Resx("Fixed.de.resx");

        Assert.Equal(11, returned.Count);
        Assert.Equal(
            OpenFailures.Values.Append(RecommendationFailure).Order(StringComparer.Ordinal),
            returned.Order(StringComparer.Ordinal));
        Assert.All(returned, text => Assert.Equal(german[text], new Texts(TestCulture.German).Fixed(text)));

        ProposeDraft draft = new() { Question = "Which editor?", Recommended = 7 };
        draft.Options[0].Title = "Vim";
        draft.Options[1].Title = "Emacs";
        draft.Deciders.Add(solo.App.OwnId);
        Assert.Null(solo.App.CheckDraft(draft));
        DecisionRequest request = new("r1", new ParticipantId(solo.App.OwnId), solo.Clock);
        request.SetQuestion("Which editor?");
        request.SetOptions([new DecisionOption("o1", "Vim", [], []), new DecisionOption("o2", "Emacs", [], [])]);
        request.SetDeciders([new ParticipantId(solo.App.OwnId)]);
        request.SetRecommendation("o7");
        DecisionException refused = Assert.Throws<DecisionException>(() => request.Open(solo.Clock.GetUtcNow()));
        Assert.Equal(RecommendationFailure, refused.Message);
        Assert.Equal("Die Empfehlung ist keine der Optionen.", new Texts(TestCulture.German).Fixed(refused.Message));
        Assert.Equal(RecommendationFailure, Texts.English.Fixed(refused.Message));
    }

    // AC-3 and AC-4: Send follows input events alone, enabled when valid and disabled again when the question clears.
    [Fact]
    public void Send_FollowsInput()
    {
        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(solo.App);
        Assert.True(cut.Find("button.send").HasAttribute("disabled"));

        cut.Find("input.question").Input("Which editor?");
        cut.FindAll("input.option-title")[0].Input("Vim");
        cut.FindAll("input.option-title")[1].Input("Emacs");
        cut.FindAll("li.person").Single(row => row.GetAttribute("data-id") == solo.App.OwnId)
            .QuerySelector("input.role-decides")!.Change(true);
        Assert.False(cut.Find("button.send").HasAttribute("disabled"));

        cut.Find("input.question").Input("");
        Assert.True(cut.Find("button.send").HasAttribute("disabled"));
    }

    // The draft the page edits (its private field): the form cannot build every refused draft (it gives one
    // person one role and keeps two option rows), so those cases change the draft itself and render again.
    private static ProposeDraft DraftOf(IRenderedComponent<ProposePage> cut)
    {
        FieldInfo field = typeof(ProposePage).GetField("draft", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("ProposePage has no draft field.");
        return (ProposeDraft)field.GetValue(cut.Instance)!;
    }
}
