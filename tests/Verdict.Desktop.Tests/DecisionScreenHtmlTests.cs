using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Bunit;
using Microsoft.AspNetCore.Components;
using Verdict.Core;

namespace Verdict.Desktop.Tests;

/// <summary>Job 1104, AC-5: the request page draws its decision part with the shared <c>DecisionScreen</c>, and its
/// HTML is what it was before (Fixtures/RequestPage, recorded from the page before the change), except for the class
/// <c>decision-screen</c> on the root. With <c>VERDICT_RECORD_HTML=1</c> the test writes the fixtures instead, for a
/// job that changes the page on purpose (docs/desktop.md, "Pages").</summary>
public sealed partial class DecisionScreenHtmlTests
{
    private const string RecordVariable = "VERDICT_RECORD_HTML";

    // bUnit's id for an element that C# code holds a reference to; the event ids keep their name without the number.
    private const string ReferenceId = "blazor:elementreference";

    // White space next to one of these elements is never drawn.
    private static readonly string[] Blocks =
        ["article", "div", "h1", "h2", "header", "li", "p", "progress", "section", "ul"];

    // app.css lays these out as a grid or a flex column, where white space alone is never drawn either.
    private static readonly string[] GridClasses = ["suggest-form", "verdict-controls"];

    [Theory]
    [InlineData("request-open")]
    [InlineData("request-decided")]
    [InlineData("add-option-open")]
    [InlineData("verdict-blocked")]
    [InlineData("send-again")]
    [InlineData("escalated-proposer-decides")]
    public async Task RequestPage_RendersTheHtmlFromBeforeTheChange(string name)
    {
        string html = Canonical(await MarkupOfAsync(name));
        string file = Path.Combine(
            LocalisationTests.RepoRoot(), "tests", "Verdict.Desktop.Tests", "Fixtures", "RequestPage", name + ".txt");
        if (Environment.GetEnvironmentVariable(RecordVariable) == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, html);
            return;
        }

        string before = (await File.ReadAllTextAsync(file)).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains("<article class=\"request-detail\">", before, StringComparison.Ordinal);
        Assert.Equal(
            before.Replace(
                "<article class=\"request-detail\">",
                "<article class=\"request-detail decision-screen\">",
                StringComparison.Ordinal),
            html);
    }

    // AC-5: the page has no markup of its own for what the shared screen draws.
    [Fact]
    public void RequestPage_DrawsItsDecisionPartWithTheSharedScreen()
    {
        string page = File.ReadAllText(
            Path.Combine(LocalisationTests.RepoRoot(), "src", "Verdict.Desktop", "RequestPage.razor"));

        Assert.Single(Regex.Matches(page, "<DecisionScreen[ \\r\\n]"));
        foreach (string own in new[]
        {
            "option-card", "option-radio", "options-grid", "radiogroup", "verdict-reason", "verdict-controls",
            "give-verdict", "suggest-new-option", "suggest-add-option", "suggest-pros", "suggest-cons",
        })
        {
            Assert.DoesNotContain(own, page, StringComparison.Ordinal);
        }
    }

    // AC-7: Verdict gets no button for a question that is no longer needed; that one is Context's.
    [Fact]
    public void Sources_HaveNoNoLongerNeededText()
    {
        string separator = Path.DirectorySeparatorChar.ToString();
        string[] files = new[] { "Verdict.Desktop", "Verdict.DecisionUi", "Verdict.Requests" }
            .SelectMany(project => Directory.GetFiles(
                Path.Combine(LocalisationTests.RepoRoot(), "src", project), "*.*", SearchOption.AllDirectories))
            .Where(file => !file.Contains(separator + "obj" + separator, StringComparison.Ordinal)
                && !file.Contains(separator + "bin" + separator, StringComparison.Ordinal))
            .Where(file => Path.GetExtension(file) is ".razor" or ".cs" or ".resx" or ".js" or ".html" or ".css")
            .ToArray();

        Assert.Contains(files, file => Path.GetExtension(file) == ".resx");
        Assert.All(files, file => Assert.DoesNotContain(
            "No longer needed", File.ReadAllText(file), StringComparison.Ordinal));
    }

    private static async Task<string> MarkupOfAsync(string name)
    {
        switch (name)
        {
            case "request-open":
            case "request-decided":
                using (Scene scene = await Scenes.BuildAsync(name))
                {
                    return scene.Cut.Markup;
                }

            case "add-option-open":
                return await AddOptionOpenAsync();
            case "verdict-blocked":
                return await BlockedAsync();
            case "send-again":
                return await SendAgainAsync();
            default:
                return await EscalatedAsync();
        }
    }

    // Carol is consulted: she has the suggest controls, and the Add option form is open.
    private static async Task<string> AddOptionOpenAsync()
    {
        using Trio trio = new();
        using Pages pages = new();
        await trio.AskAsync();
        IRenderedComponent<RequestPage> cut = Render(pages, trio.C);
        StaleClick.Click(cut, () => cut.Find("button.suggest-add-option"));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".suggest-form textarea.suggest-cons")), Wait.Limit);
        return cut.Markup;
    }

    // Bob decides, but Carol, who is consulted, has not commented yet.
    private static async Task<string> BlockedAsync()
    {
        using Trio trio = new();
        using Pages pages = new();
        await trio.AskAsync();
        IRenderedComponent<RequestPage> cut = Render(pages, trio.B);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("p.blocked")), Wait.Limit);
        return cut.Markup;
    }

    // Bob gave his verdict, and Alice has not taken it yet.
    private static async Task<string> SendAgainAsync()
    {
        using Trio trio = new();
        using Pages pages = new();
        ProposeDraft draft = trio.Draft();
        draft.Rule = DecisionRule.SingleOwner;
        draft.Consulted.Clear();
        Assert.Null(trio.A.Send(draft).Error);
        await Network.PollAsync(trio.A, trio.B);
        IRenderedComponent<RequestPage> cut = Render(pages, trio.B);
        StaleClick.Act(cut, () => cut.Find(".option[data-id=o2] input.option-radio"), radio => radio.Change(true));
        StaleClick.Click(cut, () => cut.Find("button.give-verdict"));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("button.resend-verdict")), Wait.Limit);
        return cut.Markup;
    }

    // Alice asked, decides with Bob, gave her own verdict, and the deadline escalated the request to her: both
    // decide boxes are on the page, and her own verdict is blocked while the cards can still be chosen.
    private static async Task<string> EscalatedAsync()
    {
        using SceneWorld world = new(Network.Start);
        using Pages pages = new();
        string key = world.Ask(world.A, new SceneRequest
        {
            Question = "Which database?",
            Context = "We outgrow files.",
            Rule = DecisionRule.AllAgree,
            First = "SQLite",
            FirstPros = "small",
            FirstCons = "one writer",
            Second = "Postgres",
            SecondPros = "many writers",
            Deciders = [world.A, world.B],
            Deadline = Network.Start.AddDays(1),
            Outcome = DeadlineOutcome.Escalate,
        });
        await world.SyncAsync();
        Assert.Null(world.A.GiveVerdict(key, world.A.Find(key)!.Options[0].Id, null));
        world.At(Network.Start.AddDays(2));
        world.A.CheckDeadlines();
        await world.SyncAsync();
        IRenderedComponent<RequestPage> cut = pages.Render<RequestPage>(world.A, p => p.Add(x => x.Key, key));
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal(2, cut.FindAll("section.verdict-box").Count);
                Assert.NotEmpty(cut.FindAll("p.blocked"));
                Assert.Empty(cut.FindAll("input.option-radio[disabled]"));
            },
            Wait.Limit);
        StaleClick.Act(cut, () => cut.Find(".option[data-id=o2] input.option-radio"), radio => radio.Change(true));
        cut.WaitForAssertion(
            () => Assert.Equal("o2", cut.Find(".option-card.selected").GetAttribute("data-id")), Wait.Limit);
        return cut.Markup;
    }

    private static IRenderedComponent<RequestPage> Render(Pages pages, VerdictApp app)
    {
        return pages.Render<RequestPage>(app, p => p.Add(x => x.Key, Trio.KeyAt(app)));
    }

    // One line per tag and text, with sorted attributes, bUnit's generated ids left out and every run of white space
    // as one space, so a difference shows as one line. White space that no browser draws is left out (Undrawn): the
    // Razor compiler keeps or drops it depending on whether an @if stands next to it.
    private static string Canonical(string markup)
    {
        IHtmlDocument document = new HtmlParser().ParseDocument("<!DOCTYPE html><body>" + markup + "</body>");
        StringBuilder text = new();
        foreach (INode node in document.Body!.ChildNodes)
        {
            Append(text, node, 0);
        }

        return text.ToString();
    }

    private static void Append(StringBuilder text, INode node, int depth)
    {
        string indent = new(' ', depth * 2);
        if (node is IElement element)
        {
            text.Append(indent).Append('<').Append(element.LocalName);
            foreach (IAttr attribute in element.Attributes.OrderBy(item => item.Name, StringComparer.Ordinal))
            {
                if (attribute.Name == ReferenceId)
                {
                    continue;
                }

                string value = attribute.Name.StartsWith("blazor:", StringComparison.Ordinal) ? "" : attribute.Value;
                text.Append(' ').Append(attribute.Name).Append("=\"").Append(value).Append('"');
            }

            text.Append(">\n");
            foreach (INode child in element.ChildNodes)
            {
                Append(text, child, depth + 1);
            }

            text.Append(indent).Append("</").Append(element.LocalName).Append(">\n");
        }
        else if (!Undrawn(node))
        {
            text.Append(indent).Append('"').Append(SpacePattern().Replace(node.TextContent, " ")).Append("\"\n");
        }
    }

    // White space alone between elements: next to a block element, or in a grid or flex column.
    private static bool Undrawn(INode node)
    {
        return string.IsNullOrWhiteSpace(node.TextContent)
            && (IsBlock(node.PreviousSibling) || IsBlock(node.NextSibling)
                || (node.Parent is IElement parent && GridClasses.Any(parent.ClassList.Contains)));
    }

    private static bool IsBlock(INode? node)
    {
        return node is IElement element && Blocks.Contains(element.LocalName);
    }

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex SpacePattern();
}
