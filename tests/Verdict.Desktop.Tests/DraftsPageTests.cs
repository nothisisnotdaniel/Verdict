using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Verdict.Core;
using Verdict.Core.Intake;

namespace Verdict.Desktop.Tests;

/// <summary>Job 711 AC-8: the Drafts page lists a pushed draft with "From Context:" and its note, Discard removes it,
/// Open fills the Propose form; the Request page shows the same line; pushed text renders cleaned, never as markup; the
/// Settings page shows intake refusals.</summary>
public sealed class DraftsPageTests : IDisposable
{
    private const string Note = "Notes/<b>Plan</b>‮​.md";
    private const string Question = "<b>Which</b> database?‮​";

    private readonly Solo solo = new();
    private readonly Pages pages = new();

    public void Dispose()
    {
        pages.Dispose();
        solo.Dispose();
    }

    [Fact]
    public void Drafts_ListsPushedDraft_CleanedText()
    {
        Push();

        IRenderedComponent<DraftsPage> cut = pages.Render<DraftsPage>(solo.App);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("div.draft")), Wait.Limit);
        IElement row = cut.Find("div.draft");
        Assert.Equal("<b>Which</b> database?��", row.QuerySelector(".question")!.TextContent);
        Assert.Equal("From Context: Notes/<b>Plan</b>��.md", row.QuerySelector(".from-context")!.TextContent);
        Assert.Empty(cut.FindAll("b"));
        Assert.DoesNotContain('‮', cut.Markup);
        Assert.DoesNotContain('​', cut.Markup);
    }

    [Fact]
    public void Discard_RemovesTheDraft()
    {
        Push();
        IRenderedComponent<DraftsPage> cut = pages.Render<DraftsPage>(solo.App);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("div.draft")), Wait.Limit);

        cut.Find("button.discard-draft").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("div.draft")), Wait.Limit);
        Assert.Empty(solo.App.Drafts);
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void Open_FillsTheAskForm()
    {
        Push();
        BunitContext context = pages.For(solo.App);
        context.Services.AddSingleton(new StartResult(solo.App, null));
        IRenderedComponent<App> cut = context.Render<App>();

        cut.FindAll("nav button.nav-item")
            .First(button => button.QuerySelector(".nav-label")!.TextContent == "Drafts")
            .Click();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("div.draft")), Wait.Limit);
        cut.Find("button.open-draft").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("input.question")), Wait.Limit);
        Assert.Equal("<b>Which</b> database?\uFFFD\uFFFD", cut.Find("input.question").GetAttribute("value"));
        Assert.Equal(
            ["SQLite", "<i>Postgres</i>"],
            cut.FindAll("input.option-title").Select(input => input.GetAttribute("value")));
        Assert.Equal("fast", cut.Find("textarea.option-pros").GetAttribute("value"));
        Assert.Equal(
            "From Context: Notes/<b>Plan</b>��.md (?d q-12)",
            cut.Find("p.from-context").TextContent);
        Assert.Empty(cut.FindAll("b"));
        Assert.Empty(cut.FindAll("i"));
        Assert.DoesNotContain('‮', cut.Markup);
    }

    [Fact]
    public void RequestPage_ShowsFromContext()
    {
        Push();
        string key = Assert.Single(solo.App.Drafts).Key;

        IRenderedComponent<RequestPage> cut = pages.Render<RequestPage>(solo.App, p => p.Add(x => x.Key, key));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("p.from-context")), Wait.Limit);
        Assert.Equal(
            "From Context: Notes/<b>Plan</b>��.md (?d q-12)",
            cut.Find("p.from-context").TextContent);
        Assert.Empty(cut.FindAll("b"));
    }

    [Fact]
    public void Sent_ListsNoDrafts()
    {
        Push();

        IRenderedComponent<RequestList> cut = pages.Render<RequestList>(solo.App, p => p.Add(x => x.Mine, true));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("p.empty")), Wait.Limit);
        Assert.Empty(cut.FindAll(".request"));
    }

    [Fact]
    public void Settings_ShowsIntakeRefusals()
    {
        solo.Drop("bad.json", System.Text.Encoding.UTF8.GetBytes("not json"));
        Assert.Equal(0, solo.App.TakeIntake());

        IRenderedComponent<SettingsPage> cut = pages.Render<SettingsPage>(solo.App);

        cut.WaitForAssertion(() => Assert.Equal("1", cut.Find("p.intake-refused-count").TextContent), Wait.Limit);
        Assert.Equal(PushedQuestions.Error, cut.Find("p.last-intake-refusal").TextContent);
    }

    private void Push()
    {
        byte[] bytes = PushedQuestions.Write(new PushedQuestion(
            Question,
            new ContextSource(Note, "q-12"),
            [new PushedOption("SQLite", ["fast"], []), new PushedOption("<i>Postgres</i>", [], [])]));
        solo.Drop("a1.json", bytes);
        Assert.Equal(1, solo.App.TakeIntake());
    }
}
