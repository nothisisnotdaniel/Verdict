using Bunit;
using Verdict.Desktop.Tests;

namespace Verdict.DecisionUi.Tests;

/// <summary>Job 1104: the decide box alone, as Verdict uses it for "Decide as proposer".</summary>
public sealed class DecideBoxTests : IDisposable
{
    private readonly BunitContext context = new();

    public void Dispose()
    {
        context.Dispose();
    }

    [Fact]
    public void TheHeadingNamesTheSectionOnlyWithAnId()
    {
        IRenderedComponent<DecideBox> named = context.Render<DecideBox>(parameters => parameters
            .Add(box => box.Heading, "[heading]")
            .Add(box => box.DecideText, "[decide]"));
        IRenderedComponent<DecideBox> unnamed = context.Render<DecideBox>(parameters => parameters
            .Add(box => box.Heading, "[heading]")
            .Add(box => box.HeadingId, null)
            .Add(box => box.DecideText, "[decide]"));

        Assert.Equal("verdict-heading", named.Find("section").GetAttribute("aria-labelledby"));
        Assert.Equal("verdict-heading", named.Find("h2").Id);
        Assert.False(unnamed.Find("section").HasAttribute("aria-labelledby"));
        Assert.False(unnamed.Find("h2").HasAttribute("id"));
    }

    [Fact]
    public void TheHostSetsTheClassesAndWhetherTheHintHasATitle()
    {
        int decided = 0;
        IRenderedComponent<DecideBox> cut = context.Render<DecideBox>(parameters => parameters
            .Add(box => box.Heading, "[heading]")
            .Add(box => box.Hint, "[hint]")
            .Add(box => box.HintTitle, false)
            .Add(box => box.ReasonLabel, "[reason]")
            .Add(box => box.DecideText, "[decide]")
            .Add(box => box.Message, "[error]")
            .Add(box => box.OnDecide, () => decided++)
            .Add(box => box.SectionClass, "c-section")
            .Add(box => box.HintClass, "c-hint")
            .Add(box => box.ReasonClass, "c-reason")
            .Add(box => box.ButtonClass, "c-button")
            .Add(box => box.MessageClass, "c-message"));

        Assert.Equal("[hint]", cut.Find("section.c-section > p.c-hint").TextContent);
        Assert.False(cut.Find(".c-hint").HasAttribute("title"));
        Assert.Equal("[reason]", cut.Find("input.c-reason").GetAttribute("aria-label"));
        Assert.Equal("[error]", cut.Find("p.c-message").TextContent);
        StaleClick.Click(cut, () => cut.Find("button.c-button"));
        cut.WaitForAssertion(() => Assert.Equal(1, decided), Wait.Limit);
    }

    // Job 1159: the host gets the text at every key; ReasonChanged still comes when the field loses focus.
    [Fact]
    public void TheHostGetsTheReasonWhileItIsTyped()
    {
        string typed = "";
        string changed = "";
        IRenderedComponent<DecideBox> cut = context.Render<DecideBox>(parameters => parameters
            .Add(box => box.Heading, "[heading]")
            .Add(box => box.DecideText, "[decide]")
            .Add(box => box.ReasonClass, "c-reason")
            .Add(box => box.ReasonTyped, (string text) => typed = text)
            .Add(box => box.ReasonChanged, (string text) => changed = text));

        StaleClick.Act(cut, () => cut.Find("input.c-reason"), field => field.Input("Beca"));
        Assert.Equal(("Beca", ""), (typed, changed));

        StaleClick.Change(cut, () => cut.Find("input.c-reason"), "Because");
        Assert.Equal("Because", changed);
    }
}
