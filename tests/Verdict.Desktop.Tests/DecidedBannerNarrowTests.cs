using System.Text.RegularExpressions;

namespace Verdict.Desktop.Tests;

/// <summary>Job 829: below 760 px the Decided banner stacks the Reopen row under the decision text, and each reason's
/// author shares one line with the quote. The tests read app.css and docs/desktop.md from the repo only.</summary>
public sealed partial class DecidedBannerNarrowTests
{
    private const string NarrowMedia = "@media (max-width: 760px)";

    private static readonly string[] RowClasses =
        [".reopen-row", ".reopen-label", ".reopen-label-text", ".reopen-deadline"];

    // AC-1, AC-4: one @media (max-width: 760px) block; in it the banner is a column and the reopen section
    // left-aligned; it names none of the row's classes, so the row itself stays one line.
    [Fact]
    public void NarrowRule_StacksTheReopenSection_AndLeavesTheRowAlone()
    {
        string css = MockupParityTests.AppCss();
        Assert.Single(NarrowMediaPattern().Matches(css));

        List<(string Media, string Selectors, string Body)> narrow = Narrow(css);
        Dictionary<string, string> banner = Single(narrow, ".decided-banner");
        Assert.Equal("column", banner["flex-direction"]);
        Assert.Equal("stretch", banner["align-items"]);
        Dictionary<string, string> section = Single(narrow, ".reopen-section");
        Assert.Equal("flex-start", section["align-items"]);

        foreach ((string _, string selectors, string body) in narrow)
        {
            foreach (string name in RowClasses)
            {
                Assert.False(ClassIn(selectors, name), $"{selectors} names {name}");
                Assert.DoesNotContain(name, body, StringComparison.Ordinal);
            }
        }
    }

    // AC-1, AC-6: the reason's li collapses the source line break after the author, and the quote keeps its own.
    [Fact]
    public void ReasonRules_PutTheAuthorAndTheQuoteOnOneLine()
    {
        Dictionary<string, Dictionary<string, string>> rules =
            MockupParityTests.Rules(MockupParityTests.AppCss());

        Assert.Equal("normal", rules["li.decided-reason"]["white-space"]);
        Assert.Equal("pre-line", rules["q.reason-text"]["white-space"]);
        // .wrap-text keeps the mockup's pre-line; li.decided-reason is more specific, so it wins.
        Assert.Equal("pre-line", rules[".wrap-text"]["white-space"]);
    }

    // AC-7: no colour literal in the rules this job adds.
    [Fact]
    public void AddedRules_HoldNoColourLiteral()
    {
        string css = MockupParityTests.AppCss();
        List<(string Media, string Selectors, string Body)> added =
        [
            .. Narrow(css),
            .. MockupParityTests.Blocks(css).Where(block => block.Media.Length == 0
                && block.Selectors is "li.decided-reason" or "q.reason-text"),
        ];

        Assert.Equal(4, added.Count);
        foreach ((string _, string selectors, string body) in added)
        {
            foreach ((string property, string value) in MockupParityTests.Declarations(body))
            {
                Assert.False(ColourPattern().IsMatch(value), $"{selectors}: {property}: {value}");
            }
        }
    }

    // AC-2, AC-8: the Request page paragraph names the narrow rule and the one-line reason, the stale texts are gone
    // and each new figure says whether it was measured or estimated.
    [Fact]
    public void Docs_DescribeTheNarrowRuleAndTheOneLineReason()
    {
        string docs = SpacePattern().Replace(
            File.ReadAllText(Path.Combine(LocalisationTests.RepoRoot(), "docs", "desktop.md")), " ");
        int start = docs.IndexOf("The asker's Reopen (optional new deadline, local time)", StringComparison.Ordinal);
        int end = docs.IndexOf("A refusal shows under that row", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "the Request page paragraph");
        string paragraph = docs[start..end];

        Assert.Contains("760 px", paragraph, StringComparison.Ordinal);
        Assert.Contains("stacks under the decision text", paragraph, StringComparison.Ordinal);
        Assert.Contains("share one line where the width allows", paragraph, StringComparison.Ordinal);
        Assert.DoesNotContain("There is no narrow-window layout yet", docs, StringComparison.Ordinal);
        Assert.DoesNotContain("its author on a line of its own", docs, StringComparison.Ordinal);
        Assert.DoesNotContain("about 320 px", paragraph, StringComparison.Ordinal);

        string height = Sentence(paragraph, "tall at the default");
        Assert.Matches(MarkPattern(), height);
        string limit = Sentence(paragraph, "wider than the banner");
        Assert.Matches(MarkPattern(), limit);
    }

    private static List<(string Media, string Selectors, string Body)> Narrow(string css)
    {
        return [.. MockupParityTests.Blocks(css).Where(block => block.Media == NarrowMedia)];
    }

    private static Dictionary<string, string> Single(
        List<(string Media, string Selectors, string Body)> blocks, string selector)
    {
        (string _, string _, string body) = Assert.Single(blocks, block => block.Selectors == selector);
        return MockupParityTests.Declarations(body).ToDictionary(pair => pair.Property, pair => pair.Value);
    }

    /// <summary>The sentence of <paramref name="text"/> that holds <paramref name="part"/>.</summary>
    private static string Sentence(string text, string part)
    {
        int at = text.IndexOf(part, StringComparison.Ordinal);
        Assert.True(at >= 0, "no sentence with \"" + part + "\"");
        int from = text.LastIndexOf(". ", at, StringComparison.Ordinal);
        int to = text.IndexOf(". ", at, StringComparison.Ordinal);
        return text[(from < 0 ? 0 : from)..(to < 0 ? text.Length : to)];
    }

    private static bool ClassIn(string selectors, string name)
    {
        return Regex.IsMatch(selectors, Regex.Escape(name) + @"(?![\w-])", RegexOptions.CultureInvariant);
    }

    [GeneratedRegex(@"@media\s*\(\s*max-width:\s*760px\s*\)\s*\{", RegexOptions.CultureInvariant)]
    private static partial Regex NarrowMediaPattern();

    [GeneratedRegex(@"#|rgba?\(|hsla?\(", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ColourPattern();

    [GeneratedRegex(@"\b(measured|estimated)\b", RegexOptions.CultureInvariant)]
    private static partial Regex MarkPattern();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex SpacePattern();
}
