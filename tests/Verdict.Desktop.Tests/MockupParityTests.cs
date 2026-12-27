using System.Globalization;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Bunit;

namespace Verdict.Desktop.Tests;

/// <summary>Job 741: app.css against the stylesheet of docs/design/mockup.html. Every mockup rule for a class the
/// app's screens render is in app.css with the same selector and declarations, except the listed entries (AC-1);
/// the tokens equal the mockup's, are its opaque blends or are rows of the docs/themes.md "Contrast" table (AC-2).
/// Files are read from the repository; each scene has its own instances, relay, fake clock and temp folder.</summary>
public sealed partial class MockupParityTests
{
    private const int MostExceptions = 25;

    // The one exceptions list of AC-1 (selector, property, reason), repeated in docs/desktop.md, "Screenshots".
    internal static readonly (string Selector, string Property, string Reason)[] Exceptions =
    [
        (".nav-item", "color", "--text-sidebar, so a theme's sidebar-text has a token (docs/themes.md)"),
        (".nav-badge", "color", "--text-badge, so a theme's tag-text has a token (docs/themes.md)"),
        (".conn-dot-connected", "background-color", "--conn-connected, the relay state's own token"),
        (".verified-icon", "color", "--verified-fg, the verified mark's own token and contrast pair"),
        (".input", "width", "calc(100% - 22px): the app keeps the browser's content-box sizing"),
        (".textarea", "width", "calc(100% - 22px): the app keeps the browser's content-box sizing"),
        (".rule-desc", "display", "the mockup hides it for its DEMO toggle; the app renders only the chosen rule's"),
        (".relay-inline-status", "display", "the mockup hides it for its DEMO control; the app renders one state"),
        (".rec-toggle-track::after", "background-color", "--toggle-knob: no colour literal outside the tokens"),
    ];

    // The mockup's state selectors hang on its DEMO radio inputs; the app sets a class instead (first match wins).
    private static readonly (string MockupPart, string AppSelector)[] StateSelectors =
    [
        ("label.nav-item[for=\"nav-inbox\"] .nav-icon", ".nav-item.active .nav-icon"),
        ("label.nav-item[for=\"nav-inbox\"]", ".nav-item.active"),
        ("label[for=\"opt-sqlite\"] .option-select-check", ".option-card.selected .option-select-check"),
        ("label[for=\"opt-sqlite\"]", ".option-card.selected"),
    ];

    // Tokens of the mockup's canvas around the window, which the app does not have.
    private static readonly string[] CanvasTokens =
        ["--bg-desktop", "--shadow-window", "--window-width", "--window-height"];

    // AC-2: the tokens that keep alpha; neither is in a contrast pair or a theme key.
    private static readonly string[] AlphaTokens = ["--accent-ring", "--shadow-color"];

    // AC-2: the rgba() tokens blended over the sidebar; every other one is blended over the surface.
    private static readonly string[] OverSidebar = ["--bg-badge", "--bg-nav-active", "--bg-nav-hover"];

    // AC-2: every token whose colour differs from the mockup's text, as "token mode".
    private static readonly string[] Changed =
    [
        "--border-strong light", "--text-muted light",
        "--accent-primary dark", "--border-strong dark", "--text-on-accent dark",
    ];

    private static readonly string[] Blended =
    [
        "--bg-badge light", "--bg-nav-active light", "--bg-nav-hover light",
        "--bg-badge dark", "--bg-nav-active dark", "--bg-nav-hover dark", "--con-bg dark", "--pro-bg dark",
        "--status-decided-bg dark", "--status-decided-border dark",
        "--status-escalated-bg dark", "--status-escalated-border dark",
        "--status-open-bg dark", "--status-open-border dark",
        "--status-reminder-bg dark", "--status-reminder-border dark",
        "--status-waiting-bg dark", "--status-waiting-border dark",
    ];

    // AC-1: each mockup rule for rendered classes is in app.css as it is; the differences are exactly the list.
    [Fact]
    public async Task Rules_OfRenderedClasses_EqualTheMockupExceptTheList()
    {
        HashSet<string> rendered = await RenderedClassesAsync();
        Dictionary<string, Dictionary<string, string>> mockup = Rules(MockupCss());
        Dictionary<string, Dictionary<string, string>> app = Rules(AppCss());

        List<string> differences = [];
        int compared = 0;
        foreach ((string selector, Dictionary<string, string> wanted) in mockup)
        {
            string[] classes = [.. ClassPattern().Matches(selector).Select(match => match.Groups[1].Value)];
            if (selector.Contains('#') || classes.Length == 0 || !classes.All(rendered.Contains))
            {
                continue;
            }

            compared++;
            Assert.True(app.TryGetValue(selector, out Dictionary<string, string>? got), "app.css lacks " + selector);
            foreach (string property in wanted.Keys.Union(got!.Keys).Order(StringComparer.Ordinal))
            {
                if (wanted.GetValueOrDefault(property) != got.GetValueOrDefault(property))
                {
                    differences.Add(selector + " | " + property);
                }
            }
        }

        Assert.True(compared > 150, "Only " + compared + " mockup rules were compared.");
        Assert.True(Exceptions.Length <= MostExceptions);
        Assert.All(Exceptions, entry => Assert.False(string.IsNullOrWhiteSpace(entry.Reason)));
        Assert.Equal(
            Exceptions.Select(entry => entry.Selector + " | " + entry.Property).Order(StringComparer.Ordinal),
            differences.Order(StringComparer.Ordinal));

        // The classes the app sets where the mockup uses a checked DEMO input carry the same declarations.
        HashSet<string> states = [];
        foreach ((string selector, Dictionary<string, string> wanted) in mockup)
        {
            (string MockupPart, string AppSelector) state = StateSelectors.FirstOrDefault(
                entry => selector.Contains(entry.MockupPart, StringComparison.Ordinal));
            if (state.AppSelector is null)
            {
                continue;
            }

            states.Add(state.AppSelector);
            Assert.Equal(
                wanted.OrderBy(pair => pair.Key, StringComparer.Ordinal),
                app[state.AppSelector].OrderBy(pair => pair.Key, StringComparer.Ordinal));
        }

        Assert.Equal(StateSelectors.Length, states.Count);
    }

    // AC-1: the list in docs/desktop.md repeats the test's list.
    [Fact]
    public void Exceptions_AreRepeatedInTheDocs()
    {
        string docs = Read("docs", "desktop.md");

        Assert.Equal(
            Exceptions.Select(entry => entry.Selector + " | " + entry.Property),
            Rows(docs, "Rules that differ from the mockup").Select(row => row[0] + " | " + row[1]));
    }

    // AC-2: non-colour tokens and #hex colours equal the mockup's; an rgba() background or border is its opaque
    // blend over the backing token; every other difference is a row of the "Contrast" table.
    [Fact]
    public void Tokens_EqualTheMockupOrAreListedInTheDocs()
    {
        string docs = Read("docs", "themes.md");
        List<string[]> contrastRows = Rows(docs, "Changes to the mockup palette");
        List<string[]> blendRows = Rows(docs, "Opaque blends");
        List<string> changed = [];
        List<string> blended = [];

        foreach (bool dark in new[] { false, true })
        {
            string mode = dark ? "dark" : "light";
            Dictionary<string, string> app = Tokens(AppCss(), dark);
            foreach ((string token, string wanted) in Tokens(MockupCss(), dark, inherit: false))
            {
                if (CanvasTokens.Contains(token))
                {
                    continue;
                }

                Assert.True(app.TryGetValue(token, out string? got), "app.css lacks " + token + " (" + mode + ")");
                Match rgba = RgbaPattern().Match(wanted);
                if (token == "--accent-ring")
                {
                    Assert.True(rgba.Success);
                    Assert.Equal(Hex(Channels(rgba)) + Alpha(rgba).ToString("x2", CultureInfo.InvariantCulture), got);
                }
                else if (rgba.Success && rgba.Length == wanted.Length)
                {
                    string backing = OverSidebar.Contains(token) ? "--bg-sidebar" : "--bg-surface";
                    int[] blend = Blend(Channels(rgba), Opacity(rgba), Parse(app[backing]));
                    int[] shown = Parse(got!);
                    Assert.All(Enumerable.Range(0, 3), i => Assert.InRange(shown[i], blend[i] - 2, blend[i] + 2));
                    Assert.Contains(blendRows, row => row.SequenceEqual([token, mode, wanted, backing, got]));
                    blended.Add(token + " " + mode);
                }
                else if (!wanted.StartsWith('#'))
                {
                    // Fonts, sizes, spacing, radii and the shadows' geometry (their colour is --shadow-color).
                    Assert.Equal(
                        ShadowColourPattern().Replace(wanted, "colour"), ShadowColourPattern().Replace(got!, "colour"));
                }
                else if (wanted != got)
                {
                    Assert.Contains(contrastRows, row => row[..4].SequenceEqual([token, mode, wanted, got]));
                    changed.Add(token + " " + mode);
                }
            }

            // Only --accent-ring and --shadow-color keep alpha: every other colour token is #rrggbb.
            foreach ((string token, string value) in app.Where(pair => pair.Value.StartsWith('#')))
            {
                int length = AlphaTokens.Contains(token) ? 9 : 7;
                Assert.True(value.Length == length, token + " (" + mode + ") is " + value);
            }
        }

        Assert.Equal(Changed.Order(StringComparer.Ordinal), changed.Order(StringComparer.Ordinal));
        Assert.Equal(Blended.Order(StringComparer.Ordinal), blended.Order(StringComparer.Ordinal));
        Assert.Equal(Changed.Length, contrastRows.Count);
        Assert.Equal(Blended.Length, blendRows.Count);
    }

    // Job 759, AC-1: the mockup's "active sidebar item" rules select .nav-item labels only, so no other label for
    // a nav radio (the Back control, the relay link) takes the active item's look; their declarations are as before.
    [Fact]
    public void Mockup_ActiveItemRules_SelectNavItemLabelsOnly()
    {
        Dictionary<string, Dictionary<string, string>> mockup = Rules(MockupCss());
        List<string> selectors = [.. mockup.Keys.Where(selector => NavLabelPattern().IsMatch(selector))];

        Assert.Equal(16, selectors.Count);
        Assert.All(selectors, selector => Assert.All(
            NavLabelPattern().Matches(selector),
            match => Assert.Contains("nav-item", (match.Groups[1].Value + match.Groups[2].Value).Split('.'))));
        List<string> icons =
            [.. selectors.Where(selector => selector.EndsWith(" .nav-icon", StringComparison.Ordinal))];
        Assert.Equal(8, icons.Count);
        Assert.All(icons, selector => Assert.Equal(
            [Pair("color", "var(--accent-primary)"), Pair("opacity", "1")],
            mockup[selector].OrderBy(pair => pair.Key, StringComparer.Ordinal)));
        Assert.All(selectors.Except(icons), selector => Assert.Equal(
            [
                Pair("background-color", "var(--bg-nav-active)"),
                Pair("color", "var(--text-primary)"),
                Pair("font-weight", "600"),
            ],
            mockup[selector].OrderBy(pair => pair.Key, StringComparer.Ordinal)));
    }

    // Job 759, AC-2: both Back controls of the mockup are ghost buttons and no .nav-item, so no rule of AC-1
    // matches them.
    [Fact]
    public void Mockup_BackControls_AreGhostButtonsOnly()
    {
        using IHtmlDocument document = new HtmlParser().ParseDocument(Read("docs", "design", "mockup.html"));
        List<IElement> backs = [.. document.QuerySelectorAll(".back-bar label[for=\"nav-inbox\"]")];

        Assert.Equal(2, backs.Count);
        Assert.Equal(2, document.QuerySelectorAll(".back-bar").Length);
        Assert.All(backs, back => Assert.Equal(["btn", "btn-ghost"], back.ClassList.Order(StringComparer.Ordinal)));
    }

    // Job 759, AC-3: the app's Back button is a ghost button without a state class; app.css keeps the ghost
    // button transparent at rest and fills it on hover only, and no rule for the class .back sets a background.
    [Fact]
    public async Task App_BackButton_IsAGhostButtonWithoutAFill()
    {
        foreach (string name in new[] { "request-open", "request-decided" })
        {
            using Scene scene = await Scenes.BuildAsync(name);
            IElement back = Assert.Single(scene.Cut.FindAll(".back-bar button.back"));
            Assert.Contains("btn", back.ClassList);
            Assert.Contains("btn-ghost", back.ClassList);
            Assert.DoesNotContain("active", back.ClassList);
        }

        Dictionary<string, Dictionary<string, string>> app = Rules(AppCss());
        Assert.Equal("transparent", app[".btn-ghost"]["background-color"]);
        Assert.False(app[".btn-ghost"].ContainsKey("background"));
        Assert.Equal("var(--bg-nav-hover)", app[".btn-ghost:hover"]["background-color"]);
        Assert.False(app[".btn-ghost:hover"].ContainsKey("background"));

        // Every block, the ones inside @media too.
        foreach ((string _, string selectors, string body) in Blocks(AppCss()))
        {
            if (!selectors.StartsWith('@') && BackClassPattern().IsMatch(selectors))
            {
                Assert.DoesNotContain(
                    Declarations(body), pair => pair.Property is "background" or "background-color");
            }
        }
    }

    // Job 759, AC-5: the decision is in docs/desktop.md, "Screenshots".
    [Fact]
    public void BackButtonDecision_IsInTheDocs()
    {
        string docs = Read("docs", "desktop.md");
        int start = docs.IndexOf("\n## Screenshots\n", StringComparison.Ordinal);
        Assert.True(start >= 0, "docs/desktop.md lacks the Screenshots section.");
        int end = docs.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
        string section = end < 0 ? docs[start..] : docs[start..end];

        Assert.Contains("btn-ghost", section, StringComparison.Ordinal);
        Assert.Contains("label.nav-item", section, StringComparison.Ordinal);
        Assert.Contains("--bg-nav-hover", section, StringComparison.Ordinal);
    }

    private static KeyValuePair<string, string> Pair(string property, string value)
    {
        return new KeyValuePair<string, string>(property, value);
    }

    // The classes of every element of every scene (the pairs and the extras of docs/desktop.md, "Screenshots").
    private static async Task<HashSet<string>> RenderedClassesAsync()
    {
        HashSet<string> classes = new(StringComparer.Ordinal);
        foreach (string name in Scenes.Paired.Concat(Scenes.Extras))
        {
            using Scene scene = await Scenes.BuildAsync(name);
            foreach (IElement element in scene.Cut.FindAll("[class]"))
            {
                classes.UnionWith(element.ClassList);
            }
        }

        return classes;
    }

    internal static string MockupCss()
    {
        string html = Read("docs", "design", "mockup.html");
        int start = html.IndexOf("<style>", StringComparison.Ordinal) + "<style>".Length;
        return html[start..html.IndexOf("</style>", start, StringComparison.Ordinal)];
    }

    internal static string AppCss()
    {
        return Read("src", "Verdict.Desktop", "wwwroot", "app.css");
    }

    private static string Read(params string[] parts)
    {
        string path = Path.Combine([LocalisationTests.RepoRoot(), .. parts]);
        return File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    // The rules outside @media, one entry per selector of a selector list; a later declaration wins.
    internal static Dictionary<string, Dictionary<string, string>> Rules(string css)
    {
        Dictionary<string, Dictionary<string, string>> rules = new(StringComparer.Ordinal);
        foreach ((string media, string selectors, string body) in Blocks(css))
        {
            if (media.Length > 0 || selectors.StartsWith('@'))
            {
                continue;
            }

            foreach (string selector in selectors.Split(',').Select(Spaces))
            {
                if (!rules.TryGetValue(selector, out Dictionary<string, string>? declarations))
                {
                    declarations = new Dictionary<string, string>(StringComparer.Ordinal);
                    rules[selector] = declarations;
                }

                foreach ((string property, string value) in Declarations(body))
                {
                    declarations[property] = value;
                }
            }
        }

        return rules;
    }

    // The custom properties of :root: the light block, and for dark the dark block over it (unless not inherit).
    private static Dictionary<string, string> Tokens(string css, bool dark, bool inherit = true)
    {
        Dictionary<string, string> tokens = new(StringComparer.Ordinal);
        foreach ((string media, string selectors, string body) in Blocks(css))
        {
            bool darkBlock = media.Contains("prefers-color-scheme: dark", StringComparison.Ordinal);
            if (selectors != ":root" || (media.Length > 0 && !darkBlock) || (darkBlock && !dark)
                || (!darkBlock && dark && !inherit))
            {
                continue;
            }

            foreach ((string property, string value) in Declarations(body))
            {
                if (property.StartsWith("--", StringComparison.Ordinal))
                {
                    tokens[property] = value;
                }
            }
        }

        return tokens;
    }

    // Every rule block as (its @media line or "", its selector text, its body); @keyframes come as one block.
    internal static List<(string Media, string Selectors, string Body)> Blocks(string css)
    {
        string text = CommentPattern().Replace(css, "");
        List<(string Media, string Selectors, string Body)> blocks = [];
        string media = "";
        int at = 0;
        while (at < text.Length)
        {
            int open = text.IndexOf('{', at);
            int close = text.IndexOf('}', at);
            if (close >= 0 && (open < 0 || close < open))
            {
                // The end of an @media block.
                media = "";
                at = close + 1;
                continue;
            }

            if (open < 0)
            {
                break;
            }

            string head = Spaces(text[at..open]);
            if (head.StartsWith("@media", StringComparison.Ordinal))
            {
                media = head;
                at = open + 1;
                continue;
            }

            int end = open + 1;
            for (int depth = 1; depth > 0; end++)
            {
                depth += text[end] == '{' ? 1 : text[end] == '}' ? -1 : 0;
            }

            blocks.Add((media, head, text[(open + 1)..(end - 1)]));
            at = end;
        }

        return blocks;
    }

    internal static IEnumerable<(string Property, string Value)> Declarations(string body)
    {
        foreach (string declaration in body.Split(';'))
        {
            int colon = declaration.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                yield return (declaration[..colon].Trim(), Spaces(declaration[(colon + 1)..]));
            }
        }
    }

    // The rows of the first table after the line that starts with <paramref name="lead"/>: each cell without its
    // backticks; the header and the rule line are left out.
    private static List<string[]> Rows(string docs, string lead)
    {
        string[] lines = docs.Split('\n');
        int at = Array.FindIndex(lines, line => line.StartsWith(lead, StringComparison.Ordinal));
        Assert.True(at >= 0, "The docs lack a line that starts with \"" + lead + "\".");
        at = Array.FindIndex(lines, at, line => line.StartsWith('|'));
        List<string[]> rows = [];
        for (int i = at + 2; i < lines.Length && lines[i].StartsWith('|'); i++)
        {
            rows.Add([.. lines[i].Trim('|').Split('|').Select(cell => cell.Trim().Trim('`'))]);
        }

        return rows;
    }

    private static string Spaces(string text)
    {
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static int[] Channels(Match rgba)
    {
        return [.. Enumerable.Range(1, 3).Select(i => int.Parse(rgba.Groups[i].Value, CultureInfo.InvariantCulture))];
    }

    private static double Opacity(Match rgba)
    {
        return double.Parse(rgba.Groups[4].Value, CultureInfo.InvariantCulture);
    }

    private static int Alpha(Match rgba)
    {
        return (int)Math.Round(Opacity(rgba) * 255, MidpointRounding.AwayFromZero);
    }

    private static int[] Blend(int[] colour, double opacity, int[] backing)
    {
        return [.. Enumerable.Range(0, 3).Select(i => (int)Math.Round(
            (colour[i] * opacity) + (backing[i] * (1 - opacity)), MidpointRounding.AwayFromZero))];
    }

    private static int[] Parse(string hex)
    {
        Assert.Matches("^#[0-9a-f]{6}$", hex);
        return [.. Enumerable.Range(0, 3).Select(
            i => int.Parse(hex.AsSpan(1 + (2 * i), 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture))];
    }

    private static string Hex(int[] colour)
    {
        return "#" + string.Concat(colour.Select(channel => channel.ToString("x2", CultureInfo.InvariantCulture)));
    }

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex CommentPattern();

    [GeneratedRegex(@"\.([A-Za-z][\w-]*)", RegexOptions.CultureInvariant)]
    private static partial Regex ClassPattern();

    // A label for one of the six nav radios: the class names before and after its [for] attribute.
    [GeneratedRegex(
        @"label((?:\.[\w-]+)*)\[for=""nav-(?:inbox|sent|drafts|ask|peers|settings)""\]((?:\.[\w-]+)*)",
        RegexOptions.CultureInvariant)]
    private static partial Regex NavLabelPattern();

    // The class .back as a whole class (not .back-bar).
    [GeneratedRegex(@"\.back(?![\w-])", RegexOptions.CultureInvariant)]
    private static partial Regex BackClassPattern();

    [GeneratedRegex(@"rgba\(\s*(\d+),\s*(\d+),\s*(\d+),\s*([\d.]+)\s*\)", RegexOptions.CultureInvariant)]
    private static partial Regex RgbaPattern();

    [GeneratedRegex(@"rgba\([^)]*\)|var\(--shadow-color\)", RegexOptions.CultureInvariant)]
    private static partial Regex ShadowColourPattern();
}
