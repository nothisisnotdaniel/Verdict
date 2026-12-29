using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using Verdict.Desktop.Tests;

namespace Verdict.DecisionUi.Tests;

/// <summary>Job 1104: the decision screen in a small host (<see cref="Host"/>), with marker texts.</summary>
public sealed class DecisionScreenTests : IDisposable
{
    // One of each kind that must not reach the page: NUL, escape, C1, bidi override and isolate, invisible spacers.
    private const string Unsafe = "x\u0000\u001b\u0085\u202e\u2066\u200b\ufeff<b>y</b>";
    private const string Cleaned = "x\ufffd\ufffd\ufffd\ufffd\ufffd\ufffd\ufffd<b>y</b>";

    private readonly BunitContext context = new();

    public DecisionScreenTests()
    {
        context.JSInterop.Mode = JSRuntimeMode.Strict;
    }

    public void Dispose()
    {
        context.Dispose();
    }

    // AC-2
    [Fact]
    public void ShowsTheHostsQuestionCardsReasonDecideButtonAndAddOption()
    {
        IRenderedComponent<Host> cut = context.Render<Host>();

        Assert.Equal("[question]", cut.Find("h1.question").TextContent);
        IElement[] cards = [.. cut.FindAll(".option-card")];
        Assert.Equal(["a", "b"], cards.Select(card => card.GetAttribute("data-id")));
        Assert.Equal(["[title a]", "[title b]"], cut.FindAll(".option-name").Select(title => title.TextContent));
        Assert.Equal(["[pro a1]", "[pro a2]"], cards[0].QuerySelectorAll(".pro .text").Select(pro => pro.TextContent));
        Assert.Equal(["[con a]"], cards[0].QuerySelectorAll(".con .text").Select(con => con.TextContent));
        Assert.Equal("[recommended]", Assert.Single(cut.FindAll(".recommended")).TextContent);
        Assert.Equal("[reason]", cut.Find("input.verdict-reason").GetAttribute("placeholder"));
        Assert.Equal("[decide]", cut.Find("button.give-verdict").TextContent);
        Assert.Equal("[add option]", cut.Find("button.suggest-add-option").TextContent);
        Assert.Equal(
            ["[choose [title a]]", "[choose [title b]]"],
            cut.FindAll(".option-radio").Select(radio => radio.GetAttribute("aria-label")));
    }

    // AC-3
    [Fact]
    public void TheHostsButtonIsBesideTheDecideButtonAndItsClickReachesTheHost()
    {
        IRenderedComponent<Host> cut = context.Render<Host>();

        Assert.Equal(
            ["give-verdict btn btn-primary", "host-action btn"],
            cut.Find(".verdict-controls").QuerySelectorAll("button").Select(button => button.ClassName));
        StaleClick.Click(cut, () => cut.Find(".verdict-controls > .host-action"));

        Assert.Equal(1, cut.Instance.HostClicks);
        Assert.Empty(cut.Instance.Decisions);
    }

    // AC-14: decision.css lays the direct children out in one row, so their order is the order on the screen.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheHostsButtonsFollowTheDecideButtonWithAndWithoutTheReason(bool showReason)
    {
        IRenderedComponent<DecisionScreen> cut = context.Render<DecisionScreen>(parameters => parameters
            .Add(screen => screen.Question, "[question]")
            .Add(screen => screen.Options, Markers.Options)
            .Add(screen => screen.Texts, Markers.Texts)
            .Add(screen => screen.ShowReason, showReason)
            .Add(
                screen => screen.DecideActions,
                "<button class=\"host-one\">[one]</button><button class=\"host-two\">[two]</button>"));

        string[] buttons = ["give-verdict btn btn-primary", "host-one", "host-two"];
        string[] expected = showReason ? ["verdict-reason input", .. buttons] : buttons;
        Assert.Equal(expected, cut.Find(".verdict-controls").Children.Select(child => child.ClassName));
    }

    [Fact]
    public void EverySlotIsAtItsPlace()
    {
        IRenderedComponent<Host> cut = context.Render<Host>();

        Assert.Equal(
            [
                "slot-above", "question decision-title truncate", "slot-beside", "slot-below", "slot-before-options",
                "slot-under", "slot-under", "suggest-new-option", "slot-before-decide", "verdict verdict-box",
            ],
            cut.FindAll("i, h1, .suggest-new-option, .verdict").Select(element => element.ClassName));
        Assert.NotNull(cut.Find(".decision-title-row > .slot-beside"));
        Assert.NotNull(cut.Find("[data-slot=b] > .option-card + .slot-under[data-for=b]"));
    }

    // AC-6
    [Fact]
    public void ClickingACardReportsItsIdAndDecideHandsOverTheIdAndTheReason()
    {
        IRenderedComponent<Host> cut = context.Render<Host>();

        StaleClick.Change(cut, () => cut.Find("[data-id=b] .option-radio"), "b");
        cut.WaitForAssertion(
            () => Assert.Equal("b", cut.Find(".option-card.selected").GetAttribute("data-id")), Wait.Limit);
        Assert.Equal("b", cut.Instance.ChosenId);
        Assert.Equal("[title b]", cut.Find(".verdict-choice").TextContent);

        StaleClick.Change(cut, () => cut.Find(".verdict-reason"), " typed reason ");
        cut.WaitForAssertion(() => Assert.Equal(" typed reason ", cut.Instance.Reason), Wait.Limit);
        StaleClick.Click(cut, () => cut.Find(".give-verdict"));

        cut.WaitForAssertion(() => Assert.Single(cut.Instance.Decisions), Wait.Limit);
        Assert.Equal(new DecisionInput { OptionId = "b", Reason = " typed reason " }, cut.Instance.Decisions[0]);
    }

    // The whole card is the label of its radio, so a click anywhere on it chooses the option.
    [Fact]
    public void ACardIsTheLabelOfItsRadio()
    {
        IRenderedComponent<Host> cut = context.Render<Host>();

        Assert.All(cut.FindAll(".option-card"), card => Assert.Equal("LABEL", card.TagName));
        Assert.All(cut.FindAll(".option-card"), card => Assert.Single(card.QuerySelectorAll("input[type=radio]")));
        Assert.Equal("radiogroup", cut.Find(".options").GetAttribute("role"));
        Assert.Equal("[options]", cut.Find(".options").GetAttribute("aria-label"));
    }

    [Fact]
    public void DecideWithoutAChoiceReachesTheHostWithNoId()
    {
        IRenderedComponent<Host> cut = context.Render<Host>();

        StaleClick.Click(cut, () => cut.Find(".give-verdict"));

        cut.WaitForAssertion(() => Assert.Single(cut.Instance.Decisions), Wait.Limit);
        Assert.Null(cut.Instance.Decisions[0].OptionId);
    }

    // AC-6: opening focuses the title field; Send hands over what was typed.
    [Fact]
    public void AddOptionOpensFocusesItsTitleAndSendsTheTypedValues()
    {
        context.JSInterop.SetupVoid("Blazor._internal.domWrapper.focus", _ => true).SetVoidResult();
        IRenderedComponent<Host> cut = context.Render<Host>();
        Assert.Empty(cut.FindAll(".suggest-form"));

        StaleClick.Click(cut, () => cut.Find(".suggest-add-option"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".suggest-form")), Wait.Limit);
        cut.WaitForAssertion(
            () => Assert.Single(context.JSInterop.Invocations["Blazor._internal.domWrapper.focus"]), Wait.Limit);
        context.JSInterop.VerifyFocusAsyncInvoke().Arguments[0].ShouldBeElementReferenceTo(cut.Find(".suggest-text"));

        StaleClick.Change(cut, () => cut.Find(".suggest-text"), "New");
        StaleClick.Change(cut, () => cut.Find(".suggest-pros"), "p1\np2");
        StaleClick.Change(cut, () => cut.Find(".suggest-cons"), "c1");
        StaleClick.Change(cut, () => cut.Find(".suggest-reason"), "why");
        StaleClick.Click(cut, () => cut.Find(".send-suggestion"));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".suggest-form")), Wait.Limit);
        Assert.Equal(
            new NewOption { Title = "New", Pros = "p1\np2", Cons = "c1", Reason = "why" },
            Assert.Single(cut.Instance.Sent));
        // Typing renders the form again; only the opening takes the focus.
        Assert.Single(context.JSInterop.Invocations["Blazor._internal.domWrapper.focus"]);
    }

    [Fact]
    public void CancelAsksTheHostToCloseTheFormAndSendsNothing()
    {
        context.JSInterop.SetupVoid("Blazor._internal.domWrapper.focus", _ => true).SetVoidResult();
        IRenderedComponent<Host> cut = context.Render<Host>();

        StaleClick.Click(cut, () => cut.Find(".suggest-add-option"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".suggest-form")), Wait.Limit);
        StaleClick.Click(cut, () => cut.Find(".cancel-suggestion"));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".suggest-form")), Wait.Limit);
        Assert.Equal([true, false], cut.Instance.OpenChanges);
        Assert.Empty(cut.Instance.Sent);
    }

    // AC-6: choosing and the decide box are blocked separately.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void ChoosingAndDecidingAreBlockedSeparately(bool canChoose, bool blocked)
    {
        IRenderedComponent<Host> cut = context.Render<Host>(parameters => parameters
            .Add(host => host.CanChoose, canChoose)
            .Add(host => host.DecideBlocked, blocked)
            .Add(host => host.BlockedNote, "[blocked]"));

        Assert.All(cut.FindAll(".option-radio"), radio => Assert.Equal(!canChoose, radio.HasAttribute("disabled")));
        Assert.Equal(canChoose ? 0 : 2, cut.FindAll(".option-card.is-disabled").Count);
        Assert.Equal(blocked, cut.Find(".verdict-reason").HasAttribute("disabled"));
        Assert.Equal(blocked, cut.Find(".give-verdict").HasAttribute("disabled"));
        Assert.Equal(blocked ? ["[blocked]"] : [], cut.FindAll(".blocked > span").Select(note => note.TextContent));
        Assert.False(cut.Find(".host-action").HasAttribute("disabled"));
    }

    [Fact]
    public void WithoutTheDecideBoxNoneOfItsMarkupIsThere()
    {
        IRenderedComponent<Host> cut = context.Render<Host>(parameters => parameters
            .Add(host => host.ShowDecide, false)
            .Add(host => host.DecideHint, "[hint]")
            .Add(host => host.DecideBlocked, true)
            .Add(host => host.BlockedNote, "[blocked]")
            .Add(host => host.DecideMessage, "[error]"));

        Assert.Empty(cut.FindAll(
            "section, #verdict-heading, .verdict-controls, .verdict-reason, .give-verdict, .host-action, .own-verdict, "
            + ".blocked, .error"));
        Assert.Equal(2, cut.FindAll(".option-card").Count);
    }

    [Fact]
    public void WithoutOptionsTheRestStillShows()
    {
        IRenderedComponent<Host> cut = context.Render<Host>(parameters => parameters
            .Add(host => host.Options, Array.Empty<ScreenOption>()));

        Assert.Empty(cut.FindAll(".option-card"));
        Assert.Equal("[question]", cut.Find("h1").TextContent);
        Assert.Single(cut.FindAll(".suggest-add-option"));
        Assert.Single(cut.FindAll(".give-verdict"));
    }

    [Fact]
    public void WithoutTheReasonNoReasonFieldIsThere()
    {
        IRenderedComponent<Host> cut = context.Render<Host>(
            parameters => parameters.Add(host => host.ShowReason, false));

        Assert.Empty(cut.FindAll(".verdict-reason"));
        Assert.Empty(cut.FindAll(".verdict-controls input"));
        Assert.Single(cut.FindAll(".give-verdict"));
    }

    [Fact]
    public void WithoutAddOptionItsButtonIsNotThere()
    {
        IRenderedComponent<Host> cut = context.Render<Host>(
            parameters => parameters.Add(host => host.ShowAddOption, false));

        Assert.Empty(cut.FindAll(".suggest-new-option"));
    }

    [Fact]
    public void CardsThatCannotBeChosenHaveNoRadioAndMarkTheChosenOne()
    {
        IRenderedComponent<Host> cut = context.Render<Host>(
            parameters => parameters.Add(host => host.Selectable, false));

        Assert.Empty(cut.FindAll("input[type=radio], [role=radiogroup]"));
        Assert.Equal("b", cut.Find(".option-card-chosen").GetAttribute("data-id"));
        Assert.Equal("[chosen]", cut.Find(".chosen-pill").TextContent);
    }

    // AC-7: every visible or spoken text is a marker, in every state.
    [Fact]
    public void ShowsNoTextOfItsOwn()
    {
        foreach (string html in States.Html())
        {
            AngleSharp.Html.Dom.IHtmlDocument page =
                new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html);
            IEnumerable<string> texts = page.All
                .SelectMany(element => element.ChildNodes.OfType<IText>().Select(text => text.Data))
                .Concat(page.All.SelectMany(element => new[] { "aria-label", "title", "placeholder", "alt" }
                    .Select(name => element.GetAttribute(name) ?? "")));
            foreach (string text in texts)
            {
                string rest = Regex.Replace(text, @"\[(?:[^\[\]]|\[[^\[\]]*\])*\]", "").Trim();
                Assert.True(rest is "" or ":" or "+" or "−", "The library's own text: " + rest);
            }
        }
    }

    // AC-8
    [Fact]
    public void CleansEveryTextItIsGivenAndKeepsTheIds()
    {
        const string Id = "id\u202e<b>";
        ScreenOption[] options =
            [new ScreenOption { Id = Id, Title = Unsafe, Pros = [Unsafe], Cons = [Unsafe], Recommended = true }];
        IRenderedComponent<Host> cut = context.Render<Host>(parameters => parameters
            .Add(host => host.Question, Unsafe)
            .Add(host => host.Options, options)
            .Add(host => host.DecideHint, Unsafe)
            .Add(host => host.DecideBlocked, false)
            .Add(host => host.DecideMessage, Unsafe));

        StaleClick.Change(cut, () => cut.Find(".option-radio"), Id);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".verdict-choice")), Wait.Limit);
        foreach (string selector in new[]
        {
            "h1.question", ".option-name", ".pro .text", ".con .text", ".verdict-choice", ".own-verdict",
            ".verdict-error",
        })
        {
            Assert.Equal(Cleaned, cut.Find(selector).TextContent);
        }

        foreach (string selector in new[] { "h1.question", ".option-name", ".own-verdict" })
        {
            Assert.Equal(Cleaned, cut.Find(selector).GetAttribute("title"));
        }

        Assert.Equal("[choose " + Cleaned + "]", cut.Find(".option-radio").GetAttribute("aria-label"));
        Assert.Empty(cut.FindAll("b"));
        Assert.Equal(Id, cut.Instance.ChosenId);
        StaleClick.Click(cut, () => cut.Find(".give-verdict"));
        cut.WaitForAssertion(() => Assert.Equal(Id, Assert.Single(cut.Instance.Decisions).OptionId), Wait.Limit);
    }

    [Fact]
    public void CleansTheBlockedNoteAndTheAddOptionMessage()
    {
        context.JSInterop.SetupVoid("Blazor._internal.domWrapper.focus", _ => true).SetVoidResult();
        IRenderedComponent<Host> cut = context.Render<Host>(parameters => parameters
            .Add(host => host.DecideBlocked, true)
            .Add(host => host.BlockedNote, Unsafe)
            .Add(host => host.AddOptionMessage, Unsafe));

        StaleClick.Click(cut, () => cut.Find(".suggest-add-option"));
        cut.WaitForAssertion(() => Assert.Equal(Cleaned, cut.Find(".suggest-error").TextContent), Wait.Limit);
        Assert.Equal(Cleaned, cut.Find(".blocked > span").TextContent);
    }
}
