using System.Text.RegularExpressions;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 728: the token maps of each base and mode (AC-3), the key-to-token mapping and the derived status
/// colours (AC-5), the Verdict tables against the committed app.css (AC-6) and the contrast of every built-in theme
/// and the preset (AC-7). app.css is read from the repository with line endings normalised.</summary>
public sealed partial class ThemeTokensTests
{
    private static readonly ThemeBase[] Bases =
        [ThemeBase.Verdict, ThemeBase.System, ThemeBase.Light, ThemeBase.Dark, ThemeBase.Cream];

    [GeneratedRegex("^--[a-z0-9-]+$")]
    private static partial Regex TokenName();

    [GeneratedRegex("^#[0-9a-f]{6}([0-9a-f]{2})?$")]
    private static partial Regex TokenValue();

    [GeneratedRegex(@"(--[a-z0-9-]+)\s*:\s*([^;]+);")]
    private static partial Regex CustomProperty();

    [GeneratedRegex("^#[0-9a-f]{6}([0-9a-f]{2})?$")]
    private static partial Regex Hex();

    // AC-6 (with the AC-7 changes): the Verdict tables equal the colour tokens of app.css's light and dark blocks.
    [Fact]
    public void VerdictTables_EqualAppCss()
    {
        Dictionary<string, string> light = Colours(Block(dark: false));
        Dictionary<string, string> dark = Colours(Block(dark: true));

        Assert.Equal(light.OrderBy(pair => pair.Key, StringComparer.Ordinal),
            ThemeTokens.Verdict(dark: false).OrderBy(pair => pair.Key, StringComparer.Ordinal));
        Assert.Equal(dark.OrderBy(pair => pair.Key, StringComparer.Ordinal),
            ThemeTokens.Verdict(dark: true).OrderBy(pair => pair.Key, StringComparer.Ordinal));
        Assert.Equal(ThemeTokens.Names.Order(StringComparer.Ordinal), light.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("#6a717f", light["--text-muted"]);
        Assert.Equal("#4d80ef", dark["--accent-primary"]);
    }

    // AC-3: every map holds only token names and colours that pass verdict.js's patterns; Verdict and System follow
    // the OS mode, Light, Dark and Cream do not; only Cream has a sidebar map.
    [Fact]
    public void Resolve_MapsPerBaseAndMode()
    {
        foreach (ThemeBase theme in Bases)
        {
            ThemeTokenMaps maps = ThemeTokens.Resolve(theme, null, null);
            foreach (ThemeModeTokens mode in new[] { maps.Light, maps.Dark })
            {
                Assert.All(mode.Root.Concat(mode.Sidebar), pair =>
                {
                    Assert.Matches(TokenName(), pair.Key);
                    Assert.Matches(TokenValue(), pair.Value);
                });
                Assert.Equal(ThemeTokens.Names.Count, mode.Root.Count);
                Assert.Equal(theme == ThemeBase.Cream ? ThemeTokens.Names.Count : 0, mode.Sidebar.Count);
            }

            bool fixedMode = theme is ThemeBase.Light or ThemeBase.Dark or ThemeBase.Cream;
            Assert.Equal(fixedMode, maps.Light.Root.SequenceEqual(maps.Dark.Root));
        }

        ThemeTokenMaps system = ThemeTokens.Resolve(ThemeBase.System, null, null);
        Assert.Equal(ThemeTokens.Table(ThemeSet.ContextLight), system.Light.Root);
        Assert.Equal(ThemeTokens.Table(ThemeSet.ContextDark), system.Dark.Root);
        Assert.Equal(ThemeTokens.Table(ThemeSet.ContextLight), ThemeTokens.Resolve(ThemeBase.Light, null, null).Dark.Root);
        Assert.Equal(ThemeTokens.Table(ThemeSet.ContextDark), ThemeTokens.Resolve(ThemeBase.Dark, null, null).Light.Root);
        ThemeTokenMaps cream = ThemeTokens.Resolve(ThemeBase.Cream, null, null);
        Assert.Equal(ThemeTokens.Table(ThemeSet.CreamCard), cream.Dark.Root);
        Assert.Equal(ThemeTokens.Table(ThemeSet.CreamFrame), cream.Dark.Sidebar);
        Assert.Equal(ThemeTokens.Verdict(dark: true), ThemeTokens.Resolve(ThemeBase.Verdict, null, null).Dark.Root);
    }

    // AC-5: Context's keys land on the documented tokens; the status colours of a Context set are the Verdict set's.
    [Fact]
    public void ContextSets_MapOntoTheTokens()
    {
        IReadOnlyDictionary<string, string> light = ThemeTokens.Table(ThemeSet.ContextLight);
        IReadOnlyDictionary<string, string> frame = ThemeTokens.Table(ThemeSet.CreamFrame);

        Assert.Equal(
            ["#ffffff", "#ffffff", "#f5f5f7", "#f2f2f4", "#1d1d1f", "#1d1d1f", "#6e6e73", "#6e6e73", "#d2d2d7",
                "#63b8ff2e", "#1a70bc", "#1a70bc", "#ffffff", "#e4e4e8", "#e3ecfa", "#1f4f99", "#d70015", "#8a6100"],
            new[]
            {
                "--bg-window", "--bg-surface", "--bg-surface-subtle", "--bg-sidebar", "--text-primary", "--text-sidebar",
                "--text-muted", "--border-strong", "--border-default", "--accent-ring", "--accent-primary",
                "--border-focus", "--text-on-accent", "--bg-nav-active", "--bg-badge", "--text-badge", "--error-fg",
                "--conn-missing",
            }.Select(token => light[token]));
        Assert.Equal("#ff6a5c40", frame["--accent-ring"]);
        Assert.Equal(ThemeTokens.Verdict(dark: false)["--status-open-bg"], light["--status-open-bg"]);
        Assert.Equal(ThemeTokens.Verdict(dark: true)["--pro-fg"], frame["--pro-fg"]);
        Assert.Equal(ThemeTokens.Verdict(dark: true)["--verified-fg"], frame["--verified-fg"]);
    }

    // AC-5: every Context key but todo-text sets a token, and together they cover backgrounds, text, lines, accent,
    // selection, badge, error and warning tokens.
    [Fact]
    public void Mapping_CoversTheTokenGroups()
    {
        Assert.Equal(16, ThemeColours.ContextKeys.Count);
        Assert.All(ThemeColours.Keys, key =>
        {
            Assert.True(ThemeTokens.Mapping.ContainsKey(key), key);
            Assert.Equal(key == "todo-text", ThemeTokens.Mapping[key].Count == 0);
            Assert.All(ThemeTokens.Mapping[key], token => Assert.Contains(token, ThemeTokens.Names));
        });
        HashSet<string> covered = ThemeColours.ContextKeys.SelectMany(key => ThemeTokens.Mapping[key]).ToHashSet();
        Assert.Superset(
            new HashSet<string>
            {
                "--bg-window", "--bg-surface", "--bg-sidebar", "--text-primary", "--text-muted", "--border-default",
                "--accent-primary", "--bg-nav-active", "--bg-badge", "--error-fg", "--conn-missing",
            },
            covered);
    }

    // AC-5: a status or pro/con key sets its foreground and derives the background (12%) and border (40%) over the
    // merged background; without the key the base's own values stay.
    [Fact]
    public void StatusKeys_DeriveBackgroundAndBorder()
    {
        IReadOnlyDictionary<string, string> plain = ThemeTokens.Tokens(ThemeSet.ContextLight,
            new Dictionary<string, string> { ["open"] = "#ff0000", ["con"] = "#0000ff" });
        IReadOnlyDictionary<string, string> onGrey = ThemeTokens.Tokens(ThemeSet.ContextLight,
            new Dictionary<string, string> { ["open"] = "#ff0000", ["background"] = "#000000" });
        IReadOnlyDictionary<string, string> table = ThemeTokens.Table(ThemeSet.ContextLight);

        Assert.Equal(("#ff0000", "#ffe0e0", "#ff9999"),
            (plain["--status-open-fg"], plain["--status-open-bg"], plain["--status-open-border"]));
        Assert.Equal(("#0000ff", "#e0e0ff"), (plain["--con-fg"], plain["--con-bg"]));
        Assert.Equal(("#1f0000", "#660000"), (onGrey["--status-open-bg"], onGrey["--status-open-border"]));
        Assert.Equal(table["--status-waiting-bg"], plain["--status-waiting-bg"]);
        Assert.Equal(table["--pro-bg"], plain["--pro-bg"]);
        Assert.Equal("#e0e0ff", ThemeTokens.Mix("#0000ff", "#ffffff", ThemeTokens.StatusBackgroundShare));
    }

    // AC-5: todo-text is read and kept but changes no token; sidebar-text follows a changed text only where the base
    // has them equal.
    [Fact]
    public void DerivedKeys_TodoTextChangesNothingSidebarTextFollowsText()
    {
        Assert.Equal(ThemeTokens.Table(ThemeSet.ContextDark), ThemeTokens.Tokens(ThemeSet.ContextDark,
            new Dictionary<string, string> { ["todo-text"] = "#123456" }));

        IReadOnlyDictionary<string, string> context = ThemeTokens.Tokens(ThemeSet.ContextLight,
            new Dictionary<string, string> { ["text"] = "#222222" });
        IReadOnlyDictionary<string, string> verdict = ThemeTokens.Tokens(ThemeSet.VerdictLight,
            new Dictionary<string, string> { ["text"] = "#222222" });
        IReadOnlyDictionary<string, string> own = ThemeTokens.Tokens(ThemeSet.ContextLight,
            new Dictionary<string, string> { ["text"] = "#222222", ["sidebar-text"] = "#333333" });

        Assert.Equal(("#222222", "#222222"), (context["--text-primary"], context["--text-sidebar"]));
        Assert.Equal(("#222222", "#4b5563"), (verdict["--text-primary"], verdict["--text-sidebar"]));
        Assert.Equal("#333333", own["--text-sidebar"]);
    }

    // AC-7: every built-in theme in both modes, and Dim Cream, meets every pair (Cream also on its sidebar).
    [Fact]
    public void BuiltInThemesAndPreset_MeetEveryContrastPair()
    {
        List<(string Name, ThemeTokenMaps Maps)> themes =
            Bases.Select(theme => (theme.ToString(), ThemeTokens.Resolve(theme, null, null))).ToList();
        CustomTheme dim = ThemePresets.Find(ThemePresets.DimCream)!;
        themes.Add(("Dim Cream", ThemeTokens.Resolve(dim.Base, dim.Colours, dim.CardColours)));

        foreach ((string name, ThemeTokenMaps maps) in themes)
        {
            foreach (IReadOnlyDictionary<string, string> tokens in new[]
                {
                    maps.Light.Root, maps.Dark.Root, maps.Light.Sidebar, maps.Dark.Sidebar,
                }.Where(tokens => tokens.Count > 0))
            {
                IReadOnlyList<(ContrastPair Pair, double Ratio)> failures = ThemeTokens.Failures(tokens);
                Assert.True(failures.Count == 0, name + ": " + string.Join(", ", failures.Select(failure =>
                    failure.Pair.Foreground + " on " + failure.Pair.Background + " " + failure.Ratio)));
            }
        }
    }

    // AC-7: the listed pairs and their limits, and the WCAG 2 formula.
    [Fact]
    public void Pairs_AreTheListedOnes()
    {
        Assert.Equal(3.0, ThemeTokens.Pairs.Single(pair => pair.Foreground == "--border-focus").Minimum);
        Assert.Equal(3.0, ThemeTokens.Pairs.Single(pair => pair.Foreground == "--border-strong").Minimum);
        Assert.Contains(ThemeTokens.Pairs,
            pair => pair is { Foreground: "--text-muted", Background: "--bg-sidebar", Minimum: 4.5 });
        Assert.Contains(ThemeTokens.Pairs,
            pair => pair is { Foreground: "--text-on-accent", Background: "--accent-primary", Minimum: 4.5 });
        Assert.Contains(ThemeTokens.Pairs,
            pair => pair is { Foreground: "--status-reminder-fg", Background: "--status-reminder-bg" });
        Assert.Equal(21.0, ThemeTokens.Contrast("#000000", "#ffffff"), 2);
        Assert.Equal(4.48, ThemeTokens.Contrast("#777777", "#ffffff"), 2);
    }

    // AC-11: a pair below its limit becomes a fixed-text warning per mode; none for a built-in theme.
    [Fact]
    public void Warnings_ListPairsBelowTheirLimit()
    {
        ThemeTokenMaps low = ThemeTokens.Resolve(ThemeBase.System,
            new Dictionary<string, string> { ["text"] = "#fefefe" }, null);

        IReadOnlyList<string> warnings = ThemeTokens.Warnings(ThemeBase.System, low);

        Assert.Contains("Low contrast (light): Text on Window 1.0:1 (needs 4.5:1).", warnings);
        Assert.DoesNotContain(warnings, warning => warning.StartsWith("Low contrast (dark): Text on Window",
            StringComparison.Ordinal));
        Assert.Empty(ThemeTokens.Warnings(ThemeBase.Cream, ThemeTokens.Resolve(ThemeBase.Cream, null, null)));
    }

    private static Dictionary<string, string> Colours(string block)
    {
        Dictionary<string, string> tokens = new(StringComparer.Ordinal);
        foreach (Match match in CustomProperty().Matches(block))
        {
            string value = match.Groups[2].Value.Trim();
            if (Hex().IsMatch(value))
            {
                tokens[match.Groups[1].Value] = value;
            }
        }

        return tokens;
    }

    private static string Block(bool dark)
    {
        string css = Regex.Replace(File.ReadAllText(Path.Combine(RepoRoot(), "src", "Verdict.Desktop", "wwwroot",
            "app.css")).Replace("\r\n", "\n", StringComparison.Ordinal), @"/\*.*?\*/", "", RegexOptions.Singleline);
        int from = dark ? css.IndexOf("@media (prefers-color-scheme: dark)", StringComparison.Ordinal) : 0;
        Assert.True(from >= 0, "no dark block");
        int start = css.IndexOf(":root", from, StringComparison.Ordinal);
        return css[start..css.IndexOf('}', start)];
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
