using System.Text.RegularExpressions;

namespace Verdict.Desktop.Tests;

/// <summary>Jobs 829 and 988: when the Decided banner itself is narrower than 640 px (a container query on the
/// Request page's article) it stacks the Reopen row under the decision text, and each reason's author shares one
/// line with the quote. The tests read app.css and docs/desktop.md from the repo only.</summary>
public sealed partial class DecidedBannerNarrowTests
{
    private const string NarrowContainer = "@container request-detail (width < 640px)";

    private static readonly string[] ContainerProperties = ["container", "container-name", "container-type"];

    private static readonly string[] RowClasses =
        [".reopen-row", ".reopen-label", ".reopen-label-text", ".reopen-deadline"];

    // Job 988 AC-1, AC-2, AC-5: no width @media block is left; exactly one @container request-detail (width < 640px)
    // block holds exactly two rules: the banner is a column and the reopen section left-aligned; it names none of
    // the row's classes, so the row itself stays one line.
    [Fact]
    public void NarrowRule_StacksTheReopenSection_AndLeavesTheRowAlone()
    {
        string css = MockupParityTests.AppCss();
        Assert.Empty(WidthMediaPattern().Matches(css));
        Assert.Single(NarrowContainerPattern().Matches(css));

        List<(string Media, string Selectors, string Body)> narrow = Narrow(css);
        Assert.Equal(2, narrow.Count);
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

    // Job 988 AC-6: the article is the banner's named inline-size container, and no other rule sets a container.
    [Fact]
    public void RequestDetail_IsTheOnlyContainer()
    {
        string css = MockupParityTests.AppCss();
        Dictionary<string, string> detail = MockupParityTests.Rules(css)[".request-detail"];
        if (detail.TryGetValue("container", out string? container))
        {
            Assert.Equal("request-detail / inline-size", container);
        }
        else
        {
            Assert.Equal("request-detail", detail["container-name"]);
            Assert.Equal("inline-size", detail["container-type"]);
        }

        foreach ((string media, string selectors, string body) in AllBlocks(css))
        {
            bool sets = MockupParityTests.Declarations(body)
                .Any(pair => ContainerProperties.Contains(pair.Property, StringComparer.Ordinal));
            bool allowed = media.Length == 0 && selectors == ".request-detail";
            Assert.False(sets && !allowed, $"{selectors} sets a container");
        }
    }

    // Job 829 AC-1, AC-6: the reason's li collapses the source line break after the author, and the quote keeps
    // its own.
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

    // Job 988 AC-7: no colour literal in the rules jobs 829 and 988 add or keep.
    [Fact]
    public void AddedRules_HoldNoColourLiteral()
    {
        string css = MockupParityTests.AppCss();
        List<(string Media, string Selectors, string Body)> added =
        [
            .. Narrow(css),
            .. MockupParityTests.Blocks(css).Where(block => block.Media.Length == 0
                && block.Selectors is "li.decided-reason" or "q.reason-text" or ".request-detail"),
        ];

        Assert.Equal(5, added.Count);
        foreach ((string _, string selectors, string body) in added)
        {
            foreach ((string property, string value) in MockupParityTests.Declarations(body))
            {
                Assert.False(ColourPattern().IsMatch(value), $"{selectors}: {property}: {value}");
            }
        }
    }

    // Job 988 AC-3, AC-8: the Request page paragraph names the container rule and the one-line reason, the stale
    // 760 px texts are gone and each figure says whether it was measured or estimated.
    [Fact]
    public void Docs_DescribeTheNarrowRuleAndTheOneLineReason()
    {
        string docs = SpacePattern().Replace(
            File.ReadAllText(Path.Combine(LocalisationTests.RepoRoot(), "docs", "desktop.md")), " ");
        int start = docs.IndexOf("The asker's Reopen (optional new deadline, local time)", StringComparison.Ordinal);
        int end = docs.IndexOf("A refusal shows under that row", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "the Request page paragraph");
        string paragraph = docs[start..end];

        Assert.Contains(NarrowContainer, paragraph, StringComparison.Ordinal);
        Assert.Contains("640 px", paragraph, StringComparison.Ordinal);
        Assert.Contains("the banner's own width", paragraph, StringComparison.Ordinal);
        Assert.DoesNotContain("@media (max-width: 760px)", paragraph, StringComparison.Ordinal);
        Assert.DoesNotContain("Below 760 px window", paragraph, StringComparison.Ordinal);
        Assert.DoesNotContain("221.38 px tall at an 800 px window", paragraph, StringComparison.Ordinal);
        Assert.DoesNotContain("331.53 px at 761 px", paragraph, StringComparison.Ordinal);
        Assert.Contains("stacks under the decision text", paragraph, StringComparison.Ordinal);
        Assert.Contains("share one line where the width allows", paragraph, StringComparison.Ordinal);
        Assert.DoesNotContain("There is no narrow-window layout yet", docs, StringComparison.Ordinal);
        Assert.DoesNotContain("its author on a line of its own", docs, StringComparison.Ordinal);
        Assert.DoesNotContain("about 320 px", paragraph, StringComparison.Ordinal);

        string height = Sentence(paragraph, "tall at the default");
        Assert.Matches(MarkPattern(), height);
        string limit = Sentence(paragraph, "wider than the banner");
        Assert.Matches(MarkPattern(), limit);
        string window = Sentence(paragraph, "window of about");
        Assert.Matches(MarkPattern(), window);

        int shot = docs.IndexOf("- Request, decided:", StringComparison.Ordinal);
        Assert.True(shot >= 0, "the Request, decided screenshot line");
        string line = docs[shot..docs.IndexOf("- Sent:", shot, StringComparison.Ordinal)];
        Assert.DoesNotContain("below 760 px", line, StringComparison.Ordinal);
    }

    /// <summary>The rules inside the one container block, parsed again from its body.</summary>
    private static List<(string Media, string Selectors, string Body)> Narrow(string css)
    {
        (string _, string _, string body) = Assert.Single(
            MockupParityTests.Blocks(css), block => block.Selectors == NarrowContainer);
        return MockupParityTests.Blocks(body);
    }

    /// <summary>Every block, and the rules inside each block whose head starts with '@' (container,
    /// keyframes).</summary>
    private static IEnumerable<(string Media, string Selectors, string Body)> AllBlocks(string css)
    {
        foreach ((string media, string selectors, string body) in MockupParityTests.Blocks(css))
        {
            if (selectors.StartsWith('@'))
            {
                foreach ((string Media, string Selectors, string Body) inner in MockupParityTests.Blocks(body))
                {
                    yield return (selectors, inner.Selectors, inner.Body);
                }
            }
            else
            {
                yield return (media, selectors, body);
            }
        }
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

    [GeneratedRegex(@"@media\s*\([^)]*(max|min)-width", RegexOptions.CultureInvariant)]
    private static partial Regex WidthMediaPattern();

    [GeneratedRegex(
        @"@container\s+request-detail\s*\(\s*width\s*<\s*640px\s*\)\s*\{", RegexOptions.CultureInvariant)]
    private static partial Regex NarrowContainerPattern();

    [GeneratedRegex(@"#|rgba?\(|hsla?\(", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ColourPattern();

    [GeneratedRegex(@"\b(measured|estimated)\b", RegexOptions.CultureInvariant)]
    private static partial Regex MarkPattern();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex SpacePattern();
}
