using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AngleSharp.Dom;
using Bunit;
using Verdict.Core;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 761: the asker's "New deadline" field sits on one row with Reopen in the Decided banner, so the
/// banner is as tall as the mockup's. A asks, B decides, C is consulted; each test has its own instances, relay,
/// fake clock (local time zone UTC) and temp folder. Every wait is for a named state of the markup, bounded by
/// Wait.Limit.</summary>
public sealed partial class ReopenRowTests : IDisposable
{
    private const string LocalFormat = "yyyy-MM-ddTHH:mm";

    private static readonly string[] RowSelectors = [".reopen-row", ".reopen-label", ".reopen-deadline"];

    private static readonly string[] BannerSelectors =
    [
        ".decided-banner", ".decided-banner-main", ".decided-banner-title", ".decided-banner-meta",
        ".decided-banner-reason",
    ];

    private readonly Trio trio = new();
    private readonly Pages pages = new();

    public void Dispose()
    {
        pages.Dispose();
        trio.Dispose();
    }

    // AC-1: the banner's reopen section holds one row: the label (text, then the field), then Reopen.
    [Fact]
    public async Task Asker_SeesLabelFieldAndReopen_OnOneRow()
    {
        string key = await DecidedAsync();
        IRenderedComponent<RequestPage> cut = Decided(trio.A, key);

        IElement section = Assert.Single(cut.FindAll(".decided-banner > .reopen-section"));
        IElement row = Assert.Single(section.Children);
        Assert.Equal("DIV", row.TagName);
        Assert.Contains("reopen-row", row.ClassList);
        Assert.Equal(2, row.Children.Length);
        IElement label = row.Children[0];
        IElement button = row.Children[1];
        Assert.Equal("LABEL", label.TagName);
        Assert.Contains("reopen-label", label.ClassList);
        Assert.Equal("BUTTON", button.TagName);
        Assert.Contains("reopen", button.ClassList);
        Assert.Contains("btn", button.ClassList);
        Assert.Equal("Reopen", button.TextContent.Trim());

        // The label: its text in a span (one line, see AppCss_RowRules), then the field.
        Assert.Equal(2, label.Children.Length);
        IElement text = label.Children[0];
        IElement input = label.Children[1];
        Assert.Equal("SPAN", text.TagName);
        Assert.Contains("reopen-label-text", text.ClassList);
        Assert.Equal("New deadline", text.TextContent.Trim());
        Assert.Equal("New deadline", label.TextContent.Trim());
        Assert.False(label.HasAttribute("title"));
        Assert.False(text.HasAttribute("title"));
        Assert.Equal("INPUT", input.TagName);
        Assert.Contains("reopen-deadline", input.ClassList);
        Assert.Equal("datetime-local", input.GetAttribute("type"));
        Assert.Single(cut.FindAll("input.reopen-deadline"));
        Assert.Empty(cut.FindAll(".reopen-error"));
    }

    // AC-2: the row and the label are flex rows that never wrap; the field keeps its 30 px box; nothing in the row
    // has a margin, a min-height or a height over the button's 32 px.
    [Fact]
    public void AppCss_RowRules()
    {
        string css = MockupParityTests.AppCss();
        Dictionary<string, Dictionary<string, string>> rules = MockupParityTests.Rules(css);

        Dictionary<string, string> row = rules[".reopen-row"];
        Assert.Equal("flex", row["display"]);
        Assert.Equal("center", row["align-items"]);
        Assert.Equal("var(--space-2)", row["gap"]);
        Assert.DoesNotContain("flex-wrap", row.Keys);
        Assert.DoesNotContain("flex-direction", row.Keys);
        Assert.DoesNotContain("flex-flow", row.Keys);

        Dictionary<string, string> label = rules[".reopen-label"];
        Assert.Equal("flex", label["display"]);
        Assert.Equal("row", label["flex-direction"]);
        Assert.Equal("center", label["align-items"]);
        Assert.Equal("nowrap", label["white-space"]);
        Assert.Equal("var(--text-sm)", label["font-size"]);
        Assert.Equal("500", label["font-weight"]);
        Assert.Equal("var(--text-primary)", label["color"]);

        Dictionary<string, string> field = rules[".reopen-deadline"];
        Assert.Equal("22px", field["height"]);
        Assert.Equal("3px 8px", field["padding"]);
        Assert.Equal("150px", field["width"]);

        // The label's text stays on one line (no wrap, no fixed width or line height).
        Dictionary<string, string> text = rules[".reopen-label-text"];
        Assert.Equal("nowrap", text["white-space"]);
        Assert.DoesNotContain("max-width", text.Keys);
        Assert.DoesNotContain("line-height", text.Keys);
        Assert.DoesNotContain("text-wrap", text.Keys);
        Assert.DoesNotContain(text.Keys, property => property.StartsWith("margin", StringComparison.Ordinal));
        Assert.DoesNotContain("height", text.Keys);
        Assert.DoesNotContain("min-height", text.Keys);

        // Every block, also those inside @media.
        int seen = 0;
        foreach ((string _, string selectors, string body) in MockupParityTests.Blocks(css))
        {
            if (!RowSelectors.Any(name => ClassIn(selectors, name)))
            {
                continue;
            }

            seen++;
            foreach ((string property, string value) in MockupParityTests.Declarations(body))
            {
                Assert.False(property.StartsWith("margin", StringComparison.Ordinal), $"{selectors}: {property}");
                Assert.NotEqual("min-height", property);
                if (property == "height")
                {
                    Match pixels = PixelPattern().Match(value);
                    Assert.True(pixels.Success, $"{selectors}: height {value} is not in px");
                    Assert.True(
                        double.Parse(pixels.Groups[1].Value, CultureInfo.InvariantCulture) <= 32,
                        $"{selectors}: height {value}");
                }
            }
        }

        Assert.True(seen >= 3, $"only {seen} rules name the row's classes");
    }

    // AC-3: a future local time in the field: Reopen opens round 2 with that deadline and the banner goes.
    [Fact]
    public async Task Reopen_WithFutureDeadline_OpensRoundTwoWithIt()
    {
        string key = await DecidedAsync();
        IRenderedComponent<RequestPage> cut = Decided(trio.A, key);
        DateTimeOffset now = trio.Net.Clock.GetUtcNow();
        DateTimeOffset deadline = new DateTimeOffset(
            now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, TimeSpan.Zero).AddDays(1);

        cut.Find("input.reopen-deadline").Change(deadline.ToString(LocalFormat, CultureInfo.InvariantCulture));
        cut.Find(".reopen-row button.reopen").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".decided-banner")), Wait.Limit);
        RequestView view = trio.A.Find(key)!;
        Assert.Equal((RequestStatus.Open, 2, (DateTimeOffset?)deadline), (view.Status, view.Round, view.Deadline));
        StoredRequest stored = Assert.Single(new RequestStore(trio.Net.FolderOf("Alice")).Load());
        Assert.Equal(now, stored.Reopened);
        Assert.Empty(cut.FindAll(".reopen-row"));
        Assert.Empty(cut.FindAll(".reopen-error"));
    }

    // AC-3: the field left empty: Reopen opens round 2 with no deadline.
    [Fact]
    public async Task Reopen_WithEmptyField_OpensRoundTwoWithoutDeadline()
    {
        string key = await DecidedAsync();
        IRenderedComponent<RequestPage> cut = Decided(trio.A, key);
        Assert.Equal("", cut.Find("input.reopen-deadline").GetAttribute("value") ?? "");

        cut.Find(".reopen-row button.reopen").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".decided-banner")), Wait.Limit);
        RequestView view = trio.A.Find(key)!;
        Assert.Equal((RequestStatus.Open, 2), (view.Status, view.Round));
        Assert.Null(view.Deadline);
    }

    // AC-4: a past time is refused: the request stays decided, the fixed text shows under the row (not in it) and
    // the field keeps what was entered.
    [Fact]
    public async Task Reopen_WithPastDeadline_ShowsTheRefusalUnderTheRow()
    {
        string key = await DecidedAsync();
        IRenderedComponent<RequestPage> cut = Decided(trio.A, key);
        string entered = trio.Net.Clock.GetUtcNow().AddDays(-1).ToString(LocalFormat, CultureInfo.InvariantCulture);

        cut.Find("input.reopen-deadline").Change(entered);
        cut.Find(".reopen-row button.reopen").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("p.reopen-error")), Wait.Limit);
        IElement section = cut.Find(".decided-banner > .reopen-section");
        Assert.Equal(2, section.Children.Length);
        Assert.Contains("reopen-row", section.Children[0].ClassList);
        IElement error = section.Children[1];
        Assert.Equal("P", error.TagName);
        Assert.Contains("reopen-error", error.ClassList);
        Assert.Equal("The deadline must be in the future.", error.TextContent);
        Assert.Equal("alert", error.GetAttribute("role"));
        Assert.Empty(cut.FindAll(".reopen-row .reopen-error"));
        Assert.Equal(entered, cut.Find("input.reopen-deadline").GetAttribute("value"));
        RequestView view = trio.A.Find(key)!;
        Assert.Equal((RequestStatus.Decided, 1), (view.Status, view.Round));
    }

    // AC-5: a decider and a consulted person see the banner without the reopen section, row or field.
    [Fact]
    public async Task Participant_SeesNoReopenRow()
    {
        string key = await DecidedAsync();

        foreach (VerdictApp app in new[] { trio.B, trio.C })
        {
            IRenderedComponent<RequestPage> cut = Decided(app, key);
            Assert.Empty(cut.FindAll(".reopen-section"));
            Assert.Empty(cut.FindAll(".reopen-row"));
            Assert.Empty(cut.FindAll("input.reopen-deadline"));
            Assert.Empty(cut.FindAll("button.reopen"));
        }
    }

    // AC-6: in German the row shows the existing NewDeadline and Reopen texts; both keys are in both files once.
    [Fact]
    public async Task German_RowShowsTheExistingTexts()
    {
        Dictionary<string, string> english = Resx("Strings.resx");
        Dictionary<string, string> german = Resx("Strings.de.resx");
        Assert.Equal("New deadline", english["NewDeadline"]);
        Assert.Equal("Reopen", english["Reopen"]);
        Assert.Equal("Neue Frist", german["NewDeadline"]);
        Assert.Equal("Wieder öffnen", german["Reopen"]);
        Assert.Equal(english.Keys.Order(StringComparer.Ordinal), german.Keys.Order(StringComparer.Ordinal));
        string key = await DecidedAsync();
        Assert.Null(trio.A.SetLanguage(VerdictSettings.LanguageGerman));

        IRenderedComponent<RequestPage> cut = Decided(trio.A, key);

        Assert.Equal(german["NewDeadline"], cut.Find(".reopen-row label.reopen-label").TextContent.Trim());
        Assert.Equal(german["Reopen"], cut.Find(".reopen-row button.reopen").TextContent.Trim());
    }

    // AC-7: the banner's own rules are the mockup's, and the parity exceptions list still has its 9 entries.
    [Fact]
    public void BannerRules_AreTheMockups()
    {
        Dictionary<string, Dictionary<string, string>> app = MockupParityTests.Rules(MockupParityTests.AppCss());
        Dictionary<string, Dictionary<string, string>> mockup =
            MockupParityTests.Rules(MockupParityTests.MockupCss());

        foreach (string selector in BannerSelectors)
        {
            Assert.Equal(
                mockup[selector].OrderBy(pair => pair.Key, StringComparer.Ordinal),
                app[selector].OrderBy(pair => pair.Key, StringComparer.Ordinal));
        }

        // The only other rule that names a banner class is the app's heading reset.
        Assert.Equal(
            [.. BannerSelectors, "h2.decided-banner-title"],
            app.Keys.Where(selector => selector.Contains(".decided-banner", StringComparison.Ordinal)));
        Assert.Equal([new KeyValuePair<string, string>("margin", "0")], app["h2.decided-banner-title"]);
        Assert.Equal(9, MockupParityTests.Exceptions.Length);
        Assert.DoesNotContain(
            MockupParityTests.Exceptions,
            entry => entry.Selector.Contains("reopen", StringComparison.Ordinal)
                || entry.Selector.Contains("decided-banner", StringComparison.Ordinal));
    }

    // AC-8: docs/desktop.md says in the Request page paragraph and in the differences list that the field is on
    // one row with Reopen.
    [Fact]
    public void Docs_SayTheFieldIsOnOneRowWithReopen()
    {
        string docs = SpacePattern().Replace(
            File.ReadAllText(Path.Combine(LocalisationTests.RepoRoot(), "docs", "desktop.md")), " ");
        const string Sentence = "\"New deadline\" field is on one row with the Reopen button";

        int page = docs.IndexOf("The asker's Reopen (optional new deadline, local time)", StringComparison.Ordinal);
        int list = docs.IndexOf("- Request, decided: the asker's view", StringComparison.Ordinal);
        Assert.True(page >= 0, "the Request page paragraph");
        Assert.True(list > page, "the differences list");
        int first = docs.IndexOf(Sentence, page, StringComparison.Ordinal);
        Assert.InRange(first, page, page + 300);
        Assert.InRange(docs.IndexOf(Sentence, list, StringComparison.Ordinal), list, list + 300);
        Assert.Equal(2, docs.Split(Sentence).Length - 1);
    }

    private static bool ClassIn(string selectors, string name)
    {
        return Regex.IsMatch(selectors, Regex.Escape(name) + @"(?![\w-])", RegexOptions.CultureInvariant);
    }

    private static Dictionary<string, string> Resx(string name)
    {
        XDocument document = XDocument.Load(
            Path.Combine(LocalisationTests.RepoRoot(), "src", "Verdict.Desktop", "Resources", name));
        return document.Root!.Elements("data").ToDictionary(
            data => (string)data.Attribute("name")!,
            data => (string)data.Element("value")!,
            StringComparer.Ordinal);
    }

    /// <summary>A sends a single-owner request and B decides it two hours later; all three have it decided.</summary>
    private async Task<string> DecidedAsync()
    {
        ProposeDraft draft = trio.Draft();
        draft.Rule = DecisionRule.SingleOwner;
        (string? key, string? error) = trio.A.Send(draft);
        Assert.Null(error);
        await Network.PollAsync(trio.A, trio.B, trio.C);
        trio.Net.Clock.Advance(TimeSpan.FromHours(2));
        Assert.Null(trio.B.GiveVerdict(key!, "o1", "Small is enough."));
        await Network.PollAsync(trio.B, trio.A, trio.B, trio.C);
        foreach (VerdictApp app in new[] { trio.A, trio.B, trio.C })
        {
            Assert.Equal(RequestStatus.Decided, app.Find(key!)!.Status);
        }

        return key!;
    }

    /// <summary>The request page of <paramref name="app"/>, once it shows the Decided banner.</summary>
    private IRenderedComponent<RequestPage> Decided(VerdictApp app, string key)
    {
        IRenderedComponent<RequestPage> cut = pages.Render<RequestPage>(app, p => p.Add(x => x.Key, key));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".decided-banner")), Wait.Limit);
        return cut;
    }

    [GeneratedRegex(@"^(\d+(?:\.\d+)?)px$", RegexOptions.CultureInvariant)]
    private static partial Regex PixelPattern();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex SpacePattern();
}
