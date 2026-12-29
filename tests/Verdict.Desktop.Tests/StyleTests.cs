using System.Globalization;
using System.Text.RegularExpressions;

namespace Verdict.Desktop.Tests;

/// <summary>Job 723: the colour tokens of app.css in both themes and their contrast (AC-13), and the CSP rules for
/// the Razor sources, app.css, index.html and verdict.js (AC-14). Files are read from the repository; line endings
/// are normalised so the checks hold on every OS.</summary>
public sealed partial class StyleTests
{
    private const string Csp = "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'; "
        + "font-src 'self'; connect-src 'self'; base-uri 'none'; form-action 'none'";

    private const string IndexHtml = $"""
        <!DOCTYPE html>
        <html lang="en">
        <head>
            <meta charset="utf-8" />
            <meta http-equiv="Content-Security-Policy" content="{Csp}" />
            <meta name="viewport" content="width=device-width, initial-scale=1.0" />
            <title>Verdict</title>
            <link href="app.css" rel="stylesheet" />
        </head>
        <body>
            <app></app>
            <script src="verdict.js"></script>
            <script src="_framework/blazor.webview.js"></script>
        </body>
        </html>

        """;

    // Job 728 added verdictTheme (docs/themes.md).
    private const string VerdictJs = """
        // Copies the own peer card (the only text the page puts on the clipboard).
        window.verdictCopy = function (text) {
            return navigator.clipboard.writeText(text);
        };

        // Applies a theme (docs/themes.md): null removes the theme sheet, so app.css applies; otherwise {light, dark}, each
        // {root, sidebar} mapping a token name to a colour. Names and values are checked again here, and one constructed
        // stylesheet is adopted after app.css: no inline style, so the CSP stays as it is.
        window.verdictTheme = (function () {
            var namePattern = /^--[a-z0-9-]+$/;
            var valuePattern = /^#[0-9a-f]{6}([0-9a-f]{2})?$/;
            // The one theme sheet, kept across calls: each call drops it from adoptedStyleSheets by identity, so other
            // adopted sheets stay and the theme sheet is always last, after app.css.
            var sheet = null;

            function block(selector, map) {
                var lines = [];
                if (map && typeof map === "object") {
                    Object.keys(map).forEach(function (name) {
                        var value = map[name];
                        if (Object.prototype.hasOwnProperty.call(map, name) && namePattern.test(name)
                            && typeof value === "string" && valuePattern.test(value)) {
                            lines.push(name + ": " + value + ";");
                        }
                    });
                }

                return lines.length === 0 ? "" : selector + " {\n" + lines.join("\n") + "\n}\n";
            }

            function mode(tokens) {
                if (!tokens || typeof tokens !== "object") {
                    return "";
                }

                return block(":root", tokens.root) + block("aside.sidebar", tokens.sidebar);
            }

            return function (theme) {
                var others = document.adoptedStyleSheets.filter(function (one) { return one !== sheet; });
                if (theme === null || theme === undefined || typeof theme !== "object") {
                    document.adoptedStyleSheets = others;
                    return;
                }

                if (sheet === null) {
                    sheet = new CSSStyleSheet();
                }

                var dark = mode(theme.dark);
                sheet.replaceSync(mode(theme.light)
                    + (dark === "" ? "" : "@media (prefers-color-scheme: dark) {\n" + dark + "}\n"));
                document.adoptedStyleSheets = others.concat([sheet]);
            };
        })();

        """;

    /// <summary>CSS named colours (the common ones and every one a reviewer is likely to reach for).</summary>
    private static readonly string[] NamedColours =
    [
        "white", "black", "red", "green", "blue", "gray", "grey", "yellow", "orange", "purple", "pink", "silver",
        "navy", "teal", "maroon", "olive", "lime", "aqua", "fuchsia", "cyan", "magenta", "brown", "gold", "indigo",
        "violet", "beige", "ivory", "khaki", "coral", "salmon", "tomato", "crimson", "tan", "lavender", "plum",
        "orchid", "turquoise", "azure", "snow", "linen", "wheat", "chocolate", "sienna", "peru", "darkgray",
        "lightgray", "lightgrey", "darkgrey", "whitesmoke", "gainsboro", "dimgray", "slategray", "steelblue",
        "royalblue", "dodgerblue", "skyblue", "seagreen", "forestgreen", "firebrick", "darkred", "orangered",
    ];

    private static readonly string[] PillKinds = ["open", "waiting", "decided", "undecided", "escalated", "reminder"];

    [GeneratedRegex(@"(--[a-z0-9-]+)\s*:\s*([^;]+);")]
    private static partial Regex CustomProperty();

    [GeneratedRegex(@"#[0-9a-fA-F]{3,8}\b|\brgba?\(|\bhsla?\(", RegexOptions.IgnoreCase)]
    private static partial Regex ColourFunctionOrHex();

    [GeneratedRegex(@"https?://[^\s""']")]
    private static partial Regex UrlWithHost();

    // AC-13: every colour token of :root is redefined in the dark block.
    [Fact]
    public void Css_EveryColourTokenHasADarkValue()
    {
        Dictionary<string, string> light = Tokens(LightBlock());
        Dictionary<string, string> dark = Tokens(DarkBlock());
        string[] colours = light.Where(token => IsColour(token.Value)).Select(token => token.Key).ToArray();

        Assert.True(colours.Length >= 40, $"only {colours.Length} colour tokens");
        Assert.All(colours, name => Assert.True(dark.ContainsKey(name), $"{name} has no dark value"));
        Assert.All(dark, token => Assert.True(light.ContainsKey(token.Key), $"{token.Key} is only dark"));
    }

    // AC-13: each status pill and the body text reach at least 4.5:1 in both themes.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Css_PillsAndBodyText_ReachContrast(bool darkTheme)
    {
        Dictionary<string, string> tokens = Tokens(LightBlock());
        if (darkTheme)
        {
            foreach (KeyValuePair<string, string> token in Tokens(DarkBlock()))
            {
                tokens[token.Key] = token.Value;
            }
        }

        List<(string Fg, string Bg)> pairs =
        [
            ("--text-primary", "--bg-window"),
            ("--text-secondary", "--bg-window"),
            ("--text-primary", "--bg-sidebar"),
            ("--text-on-accent", "--accent-primary"),
            ("--text-on-accent", "--accent-primary-hover"),
        ];
        pairs.AddRange(PillKinds.Select(kind => ($"--status-{kind}-fg", $"--status-{kind}-bg")));

        Assert.All(pairs, pair =>
        {
            double ratio = Contrast(tokens[pair.Fg], tokens[pair.Bg]);
            string shown = ratio.ToString("0.00", CultureInfo.InvariantCulture);
            Assert.True(ratio >= 4.5, $"{pair.Fg} on {pair.Bg}: {shown}");
        });
    }

    // AC-13: the body takes its colours from the tokens, and each pill kind has its rule.
    [Fact]
    public void Css_BodyAndPills_UseTheTokens()
    {
        string css = Css();

        Assert.Matches(@"body\s*\{[^}]*color:\s*var\(--text-primary\);[^}]*background:\s*var\(--bg-window\);", css);
        Assert.All(PillKinds, kind => Assert.Matches(
            $@"\.status-{kind}\s*\{{[^}}]*background-color:\s*var\(--status-{kind}-bg\);"
                + $@"[^}}]*[^-]color:\s*var\(--status-{kind}-fg\);",
            css));
    }

    // AC-13: no colour literal outside the custom property declarations.
    [Fact]
    public void Css_HasNoColourLiteralOutsideTokens()
    {
        string rules = CustomProperty().Replace(StripComments(Css()), "");
        Assert.DoesNotMatch(ColourFunctionOrHex(), rules);

        string[] values = Regex.Matches(rules, @":\s*([^;{}]+);").Select(match => match.Groups[1].Value).ToArray();
        Assert.NotEmpty(values);
        Assert.All(values, value =>
        {
            foreach (string word in Regex.Split(value.ToLowerInvariant(), "[^a-z]+"))
            {
                Assert.DoesNotContain(word, NamedColours);
            }
        });
    }

    // AC-14: app.css loads nothing.
    [Fact]
    public void Css_LoadsNothing()
    {
        string css = Css();

        Assert.DoesNotContain("url(", css, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("@import", css, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("@font-face", css, StringComparison.OrdinalIgnoreCase);
    }

    // AC-14 (job 723), job 728 AC-4: index.html (with its CSP) is unchanged and verdict.js is the pinned text.
    [Fact]
    public void IndexAndScript_AreUnchanged()
    {
        Assert.Equal(Normal(IndexHtml), Normal(File.ReadAllText(Wwwroot("index.html"))));
        Assert.Equal(Normal(VerdictJs), Normal(File.ReadAllText(Wwwroot("verdict.js"))));
    }

    // Job 728 AC-4: verdictTheme builds its CSS text only from checked names and values, through a constructed
    // stylesheet: no eval, no innerHTML, no style attribute, and the same patterns as AC-3.
    [Fact]
    public void Script_ThemeUsesAConstructedSheetOnly()
    {
        string js = File.ReadAllText(Wwwroot("verdict.js"));

        Assert.DoesNotContain("eval", js, StringComparison.Ordinal);
        Assert.DoesNotContain("innerHTML", js, StringComparison.Ordinal);
        Assert.DoesNotContain("setAttribute(\"style\"", js, StringComparison.Ordinal);
        Assert.DoesNotContain(".style", js, StringComparison.Ordinal);
        Assert.DoesNotContain("Function(", js, StringComparison.Ordinal);
        Assert.Contains("window.verdictTheme", js, StringComparison.Ordinal);
        Assert.Contains("new CSSStyleSheet()", js, StringComparison.Ordinal);
        Assert.Contains("replaceSync(", js, StringComparison.Ordinal);
        Assert.Contains("adoptedStyleSheets", js, StringComparison.Ordinal);
        Assert.Contains("/^--[a-z0-9-]+$/", js, StringComparison.Ordinal);
        Assert.Contains("/^#[0-9a-f]{6}([0-9a-f]{2})?$/", js, StringComparison.Ordinal);
        Assert.Contains("@media (prefers-color-scheme: dark)", js, StringComparison.Ordinal);
        Assert.Contains("aside.sidebar", js, StringComparison.Ordinal);
        Assert.Contains(
            "<aside class=\"sidebar\"",
            File.ReadAllText(Path.Combine(RepoRoot(), "src", "Verdict.Desktop", "Sidebar.razor")),
            StringComparison.Ordinal);
    }

    // AC-14: no Razor source has an inline style, an image, a link, a URL with a host or MarkupString, and none
    // carries the mockup's demo controls.
    [Fact]
    public void Razor_KeepsTheCsp()
    {
        string[] files =
        [
            .. Directory.GetFiles(Path.Combine(RepoRoot(), "src", "Verdict.Desktop"), "*.razor"),
            .. Directory.GetFiles(Path.Combine(RepoRoot(), "src", "Verdict.DecisionUi"), "*.razor"),
        ];

        Assert.True(files.Length >= 15, $"only {files.Length} Razor files");
        Assert.Contains(files, file => Path.GetFileName(file) == "DecisionScreen.razor");
        Assert.All(files, file =>
        {
            string text = File.ReadAllText(file);
            string name = Path.GetFileName(file);
            Assert.False(text.Contains("style=", StringComparison.OrdinalIgnoreCase), $"{name}: style=");
            Assert.False(text.Contains("<img", StringComparison.OrdinalIgnoreCase), $"{name}: <img");
            Assert.False(text.Contains("<link", StringComparison.OrdinalIgnoreCase), $"{name}: <link");
            Assert.False(UrlWithHost().IsMatch(text), $"{name}: a URL with a host");
            Assert.False(text.Contains("MarkupString", StringComparison.Ordinal), $"{name}: MarkupString");
            Assert.False(text.Contains("DEMO", StringComparison.Ordinal), $"{name}: DEMO");
            Assert.False(text.Contains("theme-toggle", StringComparison.OrdinalIgnoreCase), $"{name}: theme toggle");
            Assert.False(text.Contains("variant-switch", StringComparison.OrdinalIgnoreCase), $"{name}: variant");
            Assert.False(text.Contains("Simulate rule lock", StringComparison.OrdinalIgnoreCase), $"{name}: demo");
        });
        Assert.Contains(
            "placeholder=\"https://\"",
            File.ReadAllText(Path.Combine(RepoRoot(), "src", "Verdict.Desktop", "SettingsPage.razor")),
            StringComparison.Ordinal);
    }

    // AC-13: the contrast formula itself (WCAG 2): black on white is 21:1, equal colours 1:1.
    [Fact]
    public void Contrast_FollowsWcag()
    {
        Assert.Equal(21.0, Contrast("#000000", "#ffffff"), 2);
        Assert.Equal(1.0, Contrast("#777777", "#777777"), 2);
        Assert.Equal(4.48, Contrast("#777777", "#ffffff"), 2);
    }

    private static double Contrast(string foreground, string background)
    {
        double one = Luminance(foreground);
        double two = Luminance(background);
        return (Math.Max(one, two) + 0.05) / (Math.Min(one, two) + 0.05);
    }

    private static double Luminance(string hex)
    {
        string digits = hex.Trim().TrimStart('#');
        Assert.True(digits.Length == 6, $"{hex} is not an opaque #rrggbb colour");
        double[] channels = new double[3];
        for (int index = 0; index < 3; index++)
        {
            double value = int.Parse(digits.AsSpan(index * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)
                / 255.0;
            channels[index] = value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * channels[0]) + (0.7152 * channels[1]) + (0.0722 * channels[2]);
    }

    private static bool IsColour(string value)
    {
        return ColourFunctionOrHex().IsMatch(value);
    }

    private static Dictionary<string, string> Tokens(string block)
    {
        Dictionary<string, string> tokens = new(StringComparer.Ordinal);
        foreach (Match match in CustomProperty().Matches(block))
        {
            tokens[match.Groups[1].Value] = match.Groups[2].Value.Trim();
        }

        return tokens;
    }

    /// <summary>Job 813: a theme colour swatch keeps its 36px width next to a label that wraps.</summary>
    [Fact]
    public void ThemeColourSwatchDoesNotShrink()
    {
        string css = StripComments(Css());
        int start = css.IndexOf(".theme-colour-field input {", StringComparison.Ordinal);
        Assert.True(start >= 0, "no .theme-colour-field input rule");
        string body = css[start..css.IndexOf('}', start)];
        Assert.True(body.Contains("flex: none;", StringComparison.Ordinal)
            || body.Contains("flex-shrink: 0;", StringComparison.Ordinal), "the swatch can shrink");
        Assert.Contains("width: 36px;", body, StringComparison.Ordinal);
        Assert.Contains("height: 24px;", body, StringComparison.Ordinal);
    }

    /// <summary>The first <c>:root { ... }</c> block (the light theme and the other tokens).</summary>
    private static string LightBlock()
    {
        string css = StripComments(Css());
        int start = css.IndexOf(":root", StringComparison.Ordinal);
        Assert.True(start >= 0, "no :root block");
        return css[start..css.IndexOf('}', start)];
    }

    /// <summary>The <c>:root</c> block inside <c>@media (prefers-color-scheme: dark)</c>.</summary>
    private static string DarkBlock()
    {
        string css = StripComments(Css());
        int media = css.IndexOf("@media (prefers-color-scheme: dark)", StringComparison.Ordinal);
        Assert.True(media >= 0, "no dark block");
        int start = css.IndexOf(":root", media, StringComparison.Ordinal);
        return css[start..css.IndexOf('}', start)];
    }

    private static string StripComments(string css)
    {
        return Regex.Replace(css, @"/\*.*?\*/", "", RegexOptions.Singleline);
    }

    private static string Css()
    {
        return Normal(File.ReadAllText(Wwwroot("app.css")));
    }

    private static string Normal(string text)
    {
        return text.Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static string Wwwroot(string name)
    {
        return Path.Combine(RepoRoot(), "src", "Verdict.Desktop", "wwwroot", name);
    }

    private static string RepoRoot()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Verdict.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }
}
