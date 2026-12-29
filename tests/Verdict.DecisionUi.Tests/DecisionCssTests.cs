using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;
using Verdict.Core.Tests;
using Xunit.Sdk;

namespace Verdict.DecisionUi.Tests;

/// <summary>Job 1104 (AC-10, AC-14): decision.css holds app.css's rules for the classes the library renders, under
/// <c>.decision-screen</c>, one rule of its own, and the token defaults they need.</summary>
public sealed partial class DecisionCssTests
{
    private const string Prefix = ".decision-screen ";
    private const string Dark = "@media (prefers-color-scheme: dark)";
    private const string Controls = Prefix + ".verdict-controls";
    private const string OwnRule = Controls + " { grid-auto-flow: column; }";

    [Fact]
    public void RulesAreTheAppsRulesForTheRenderedClassesInTheSameOrder()
    {
        HashSet<string> rendered = RenderedClasses();
        List<string> expected = [];
        foreach (Block block in Read(AppCss()).Where(block => !block.Selector.StartsWith('@')))
        {
            string[] selectors = [.. Selectors(block.Selector).Where(selector => IsOfTheLibrary(selector, rendered))];
            if (selectors.Length > 0)
            {
                expected.Add(Rule(selectors, block.Body));
            }
        }

        List<string> actual = [];
        foreach (Block block in WithoutTheOwnRule(DecisionCss()).Where(block => !IsTokens(block)))
        {
            string[] selectors = Selectors(block.Selector);
            Assert.All(selectors, selector => Assert.StartsWith(Prefix, selector, StringComparison.Ordinal));
            actual.Add(Rule([.. selectors.Select(selector => selector[Prefix.Length..])], block.Body));
        }

        Assert.True(expected.Count > 40, $"only {expected.Count} rules");
        Assert.Equal(expected, actual);
    }

    // AC-14: the check above takes out exactly the one rule, so any other change to it is found.
    [Fact]
    public void TheOwnRuleIsThereOnceDirectlyAfterTheControlsRuleAndNotInTheApp()
    {
        string css = DecisionCss();
        Assert.Contains(OwnRule, css, StringComparison.Ordinal);
        Assert.DoesNotContain("grid-auto-flow", AppCss(), StringComparison.Ordinal);
        WithoutTheOwnRule(css);

        foreach (string changed in new[]
        {
            css.Replace(OwnRule, "", StringComparison.Ordinal),
            css.Replace(OwnRule, OwnRule + "\n" + OwnRule, StringComparison.Ordinal),
            css.Replace(OwnRule, OwnRule.Replace("column", "row", StringComparison.Ordinal), StringComparison.Ordinal),
            css.Replace(OwnRule, OwnRule.Replace("; }", "; gap: 0; }", StringComparison.Ordinal),
                StringComparison.Ordinal),
            css.Replace(OwnRule, "", StringComparison.Ordinal) + OwnRule,
        })
        {
            Assert.ThrowsAny<XunitException>(() => WithoutTheOwnRule(changed));
        }
    }

    // The rules in app.css's at-rules that name only library classes would be missing from decision.css.
    [Fact]
    public void TheAppHasNoConditionalRuleForTheRenderedClasses()
    {
        HashSet<string> rendered = RenderedClasses();

        IEnumerable<string> conditional = Read(AppCss())
            .Where(block => block.Selector.StartsWith('@') && block.Selector != Dark)
            .SelectMany(block => Read(block.Body))
            .SelectMany(block => Selectors(block.Selector));

        Assert.DoesNotContain(conditional, selector => IsOfTheLibrary(selector, rendered));
    }

    [Fact]
    public void TokenDefaultsAreTheAppsAndCoverEveryVariable()
    {
        Dictionary<string, string> appLight = Tokens(Read(AppCss()), ":root");
        Dictionary<string, string> appDark = Tokens(Inside(Read(AppCss()), Dark), ":root");
        Dictionary<string, string> light = Tokens(Read(DecisionCss()), ":where(:root)");
        Dictionary<string, string> dark = Tokens(Inside(Read(DecisionCss()), Dark), ":where(:root)");

        Assert.All(light, token => Assert.Equal(appLight[token.Key], token.Value));
        Assert.Equal(
            appDark.Where(token => light.ContainsKey(token.Key)).OrderBy(token => token.Key, StringComparer.Ordinal),
            dark.OrderBy(token => token.Key, StringComparer.Ordinal));
        string[] used = [.. Variable().Matches(DecisionCss()).Select(match => match.Groups[1].Value).Distinct()];
        Assert.NotEmpty(used);
        Assert.Equal(used.Order(StringComparer.Ordinal), light.Keys.Order(StringComparer.Ordinal));
    }

    // AC-3, AC-10: a host's :root token always wins, because every colour comes from a zero-specificity token.
    [Fact]
    public void NoRuleOutsideTheTokenBlocksNamesAColourAndNothingIsLoaded()
    {
        foreach (Block block in Read(DecisionCss()).Where(block => !IsTokens(block)))
        {
            Assert.False(Colour().IsMatch(block.Body), block.Selector + " names a colour");
        }

        foreach (string loading in new[] { "url(", "@import", "@font-face" })
        {
            Assert.DoesNotContain(loading, DecisionCss(), StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>The blocks without the one rule that only decision.css has; fails unless it is there once, as it
    /// is named, directly after the rule it adds to.</summary>
    private static List<Block> WithoutTheOwnRule(string css)
    {
        List<Block> blocks = Read(css);
        Block own = Assert.Single(
            blocks, block => block.Body.Contains("grid-auto-flow", StringComparison.Ordinal));
        Assert.Equal(OwnRule, Rule([own.Selector], own.Body).Replace(" }", "; }", StringComparison.Ordinal));
        int at = blocks.IndexOf(own);
        Assert.Equal(Controls, blocks[at - 1].Selector);
        blocks.RemoveAt(at);
        return blocks;
    }

    private static HashSet<string> RenderedClasses()
    {
        HtmlParser parser = new();
        return States.Html()
            .SelectMany(html => parser.ParseDocument(html).All)
            .SelectMany(element => element.ClassList)
            .ToHashSet(StringComparer.Ordinal);
    }

    // The two request-detail rules serve only Verdict's Decided banner.
    private static bool IsOfTheLibrary(string selector, HashSet<string> rendered)
    {
        string[] classes = [.. ClassName().Matches(selector).Select(match => match.Groups[1].Value)];
        return classes.Length > 0 && classes.All(rendered.Contains) && !classes.Contains("request-detail");
    }

    private static bool IsTokens(Block block)
    {
        return block.Selector is ":where(:root)" or Dark;
    }

    private static string Rule(string[] selectors, string body)
    {
        return string.Join(", ", selectors) + " { " + string.Join("; ", Declarations(body)) + " }";
    }

    private static string[] Declarations(string body)
    {
        return [.. body.Split(';').Select(Spaces).Where(declaration => declaration.Length > 0)];
    }

    private static List<Block> Inside(List<Block> blocks, string selector)
    {
        return Read(Assert.Single(blocks, block => block.Selector == selector).Body);
    }

    private static Dictionary<string, string> Tokens(List<Block> blocks, string selector)
    {
        return Declarations(Assert.Single(blocks, block => block.Selector == selector).Body)
            .Where(declaration => declaration.StartsWith("--", StringComparison.Ordinal))
            .Select(declaration => declaration.Split(':', 2))
            .ToDictionary(pair => pair[0].Trim(), pair => pair[1].Trim(), StringComparer.Ordinal);
    }

    // The commas inside :has(...) or :where(...) do not part two selectors.
    private static string[] Selectors(string list)
    {
        return [.. Comma().Split(list).Select(Spaces)];
    }

    /// <summary>The blocks of the outer level, in file order; the body of an at-rule holds its rules.</summary>
    private static List<Block> Read(string css)
    {
        string text = Comment().Replace(css, "");
        List<Block> blocks = [];
        int at = 0;
        int open = text.IndexOf('{');
        while (open >= 0)
        {
            int depth = 1;
            int end = open + 1;
            while (depth > 0)
            {
                depth += text[end] switch { '{' => 1, '}' => -1, _ => 0 };
                end++;
            }

            blocks.Add(new Block { Selector = Spaces(text[at..open]), Body = text[(open + 1)..(end - 1)] });
            at = end;
            open = text.IndexOf('{', at);
        }

        return blocks;
    }

    private static string Spaces(string text)
    {
        return Whitespace().Replace(text, " ").Trim();
    }

    private static string AppCss()
    {
        return RepoFiles.ReadText("src", "Verdict.Desktop", "wwwroot", "app.css");
    }

    private static string DecisionCss()
    {
        return RepoFiles.ReadText("src", "Verdict.DecisionUi", "wwwroot", "decision.css");
    }

    private sealed class Block
    {
        public required string Selector { get; init; }

        public required string Body { get; init; }
    }

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@",(?![^(]*\))")]
    private static partial Regex Comma();

    [GeneratedRegex(@"\.([a-z][\w-]*)")]
    private static partial Regex ClassName();

    [GeneratedRegex(@"var\((--[\w-]+)")]
    private static partial Regex Variable();

    [GeneratedRegex(
        @"#[0-9a-f]{3,8}\b|\b(rgb|hsl|hwb|lab|lch|oklab|oklch|color|color-mix)a?\("
        + @"|\b(white|black|red|green|blue|gr[ae]y|yellow|orange|purple|pink|brown)\b(?!-)",
        RegexOptions.IgnoreCase)]
    private static partial Regex Colour();
}
