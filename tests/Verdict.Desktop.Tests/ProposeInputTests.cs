using AngleSharp.Dom;
using Bunit;

namespace Verdict.Desktop.Tests;

/// <summary>Job 740: the free-text fields of the Propose page update the draft, the preview and the Send check on
/// each <c>input</c> event, with no <c>change</c> or blur.</summary>
public sealed class ProposeInputTests : IDisposable
{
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
}
