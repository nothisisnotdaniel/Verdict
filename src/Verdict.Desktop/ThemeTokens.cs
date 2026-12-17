using System.Globalization;
using System.Text.Json.Serialization;
using Verdict.Identity;

namespace Verdict.Desktop;

/// <summary>One colour set a theme is built from (docs/themes.md): Verdict's two (app.css) and Context's four.
/// </summary>
internal enum ThemeSet
{
    VerdictLight,
    VerdictDark,
    ContextLight,
    ContextDark,
    CreamFrame,
    CreamCard,
}

/// <summary>The tokens of one OS mode: <c>:root</c> and, for a Cream base only, <c>aside.sidebar</c>.</summary>
internal sealed class ThemeModeTokens
{
    public ThemeModeTokens(IReadOnlyDictionary<string, string> root, IReadOnlyDictionary<string, string> sidebar)
    {
        Root = root;
        Sidebar = sidebar;
    }

    [JsonPropertyName("root")]
    public IReadOnlyDictionary<string, string> Root { get; }

    [JsonPropertyName("sidebar")]
    public IReadOnlyDictionary<string, string> Sidebar { get; }
}

/// <summary>What <c>verdictTheme</c> gets for a theme other than Verdict: the tokens for the OS light and dark
/// modes (equal for a fixed-mode base).</summary>
internal sealed class ThemeTokenMaps
{
    public ThemeTokenMaps(ThemeModeTokens light, ThemeModeTokens dark)
    {
        Light = light;
        Dark = dark;
    }

    [JsonPropertyName("light")]
    public ThemeModeTokens Light { get; }

    [JsonPropertyName("dark")]
    public ThemeModeTokens Dark { get; }
}

/// <summary>One contrast pair of docs/themes.md: a foreground token on a background token and its minimum ratio.
/// </summary>
internal sealed class ContrastPair
{
    public ContrastPair(string foreground, string background, double minimum)
    {
        Foreground = foreground;
        Background = background;
        Minimum = minimum;
    }

    public string Foreground { get; }

    public string Background { get; }

    public double Minimum { get; }
}

/// <summary>
/// The colour tokens of every built-in theme (docs/themes.md): Verdict's light and dark tables (equal to app.css,
/// checked by a test), the mapping from theme keys to tokens, the derived status colours and the contrast checks.
/// </summary>
internal static class ThemeTokens
{
    /// <summary>A status (or pro/con) background: this share of its foreground over the merged background.</summary>
    public const double StatusBackgroundShare = 0.12;

    /// <summary>A status border: this share of its foreground over the merged background.</summary>
    public const double StatusBorderShare = 0.40;

    // The status keys (each with a pill foreground, background and border). Declared first: the tables below use it.
    private static readonly string[] StatusKeys = ["open", "waiting", "decided", "undecided", "escalated", "reminder"];

    /// <summary>The colour tokens of app.css, in its order.</summary>
    public static readonly IReadOnlyList<string> Names =
    [
        "--bg-window", "--bg-sidebar", "--bg-surface", "--bg-surface-subtle", "--bg-surface-hover", "--bg-input",
        "--bg-nav-active", "--bg-nav-hover", "--bg-badge", "--border-subtle", "--border-default", "--border-strong",
        "--border-focus", "--text-primary", "--text-secondary", "--text-muted", "--text-sidebar", "--text-badge",
        "--text-on-accent", "--accent-primary", "--accent-primary-hover", "--accent-ring", "--accent-subtle",
        "--error-fg", "--verified-fg",
        "--status-open-bg", "--status-open-fg", "--status-open-border",
        "--status-waiting-bg", "--status-waiting-fg", "--status-waiting-border",
        "--status-decided-bg", "--status-decided-fg", "--status-decided-border",
        "--status-undecided-bg", "--status-undecided-fg", "--status-undecided-border",
        "--status-escalated-bg", "--status-escalated-fg", "--status-escalated-border",
        "--status-reminder-bg", "--status-reminder-fg", "--status-reminder-border",
        "--pro-fg", "--pro-bg", "--con-fg", "--con-bg",
        "--conn-connected", "--conn-offline", "--conn-missing", "--conn-checking", "--shadow-color",
        "--toggle-knob",
    ];

    /// <summary>The tokens each plain key sets (the status, pro and con keys also derive a background and border;
    /// <c>todo-text</c> sets none, <c>accent</c> sets <c>--accent-ring</c> with the set's ring alpha).</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> Mapping =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["background"] = ["--bg-window", "--bg-surface", "--bg-input"],
            ["panel"] = ["--bg-surface-subtle", "--bg-surface-hover", "--bg-nav-hover"],
            ["frame"] = ["--bg-sidebar"],
            ["text"] = ["--text-primary"],
            ["sidebar-text"] = ["--text-sidebar"],
            ["todo-text"] = [],
            ["grey"] = ["--text-secondary", "--text-muted", "--border-strong", "--conn-checking"],
            ["line"] = ["--border-subtle", "--border-default"],
            ["accent"] = ["--accent-ring"],
            ["accent-strong"] = ["--accent-primary", "--accent-primary-hover", "--border-focus"],
            ["on-accent"] = ["--text-on-accent"],
            ["selected-row"] = ["--bg-nav-active", "--accent-subtle"],
            ["tag-bg"] = ["--bg-badge"],
            ["tag-text"] = ["--text-badge"],
            ["red"] = ["--error-fg", "--conn-offline"],
            ["yellow"] = ["--conn-missing"],
            ["open"] = ["--status-open-fg", "--status-open-bg", "--status-open-border"],
            ["waiting"] = ["--status-waiting-fg", "--status-waiting-bg", "--status-waiting-border"],
            ["decided"] = ["--status-decided-fg", "--status-decided-bg", "--status-decided-border"],
            ["undecided"] = ["--status-undecided-fg", "--status-undecided-bg", "--status-undecided-border"],
            ["escalated"] = ["--status-escalated-fg", "--status-escalated-bg", "--status-escalated-border"],
            ["reminder"] = ["--status-reminder-fg", "--status-reminder-bg", "--status-reminder-border"],
            ["pro"] = ["--pro-fg", "--pro-bg"],
            ["con"] = ["--con-fg", "--con-bg"],
        };

    /// <summary>The pairs every built-in theme meets (docs/themes.md) and the editor warns about.</summary>
    public static readonly IReadOnlyList<ContrastPair> Pairs = BuildPairs();

    // Verdict's light tokens: the :root block of app.css.
    private static readonly IReadOnlyDictionary<string, string> VerdictLight = Table(
        "#ffffff", "#f5f5f7", "#ffffff", "#f9fafb", "#f3f4f6", "#ffffff",
        "#e5e5e7", "#ececee", "#e4e4e6", "#e5e7eb", "#d1d5db", "#8f95a0",
        "#2563eb", "#111827", "#4b5563", "#6a717f", "#4b5563", "#4b5563",
        "#ffffff", "#1d4ed8", "#1e40af", "#2563eb2e", "#eff6ff",
        "#b91c1c", "#065f46",
        "#eff6ff", "#1d4ed8", "#bfdbfe",
        "#fffbeb", "#92400e", "#fde68a",
        "#ecfdf5", "#065f46", "#a7f3d0",
        "#f3f4f6", "#374151", "#d1d5db",
        "#fef2f2", "#b91c1c", "#fecaca",
        "#f5f3ff", "#5b21b6", "#ddd6fe",
        "#047857", "#ecfdf5", "#b45309", "#fffbeb",
        "#065f46", "#b91c1c", "#92400e", "#9ca3af", "#0000000a",
        "#ffffff");

    // Verdict's dark tokens: the dark block of app.css.
    private static readonly IReadOnlyDictionary<string, string> VerdictDark = Table(
        "#141518", "#1a1b1f", "#1b1d22", "#16171b", "#22252b", "#121316",
        "#2f3033", "#242529", "#313235", "#272930", "#353842", "#5d616e",
        "#60a5fa", "#f3f4f6", "#a1a1aa", "#8e929f", "#a1a1aa", "#a1a1aa",
        "#141518", "#4d80ef", "#3b82f6", "#60a5fa40", "#1d2b4a",
        "#fca5a5", "#6ee7b7",
        "#1d2b4a", "#93c5fd", "#26406c",
        "#412f1c", "#fcd34d", "#674a1a",
        "#173530", "#6ee7b7", "#175443",
        "#2a2c33", "#d1d5db", "#4b505e",
        "#451f23", "#fca5a5", "#6c2c2f",
        "#30234f", "#c4b5fd", "#463573",
        "#6ee7b7", "#19332f", "#fcd34d", "#3a2f1f",
        "#6ee7b7", "#fca5a5", "#fcd34d", "#8e929f", "#00000040",
        "#ffffff");

    // Context's four sets (its ThemeColours), the 16 keys in order; sidebar-text and todo-text equal text.
    private static readonly IReadOnlyDictionary<string, string> ContextLight = ContextSet(
        "#ffffff", "#f5f5f7", "#f2f2f4", "#1d1d1f", "#6e6e73", "#d2d2d7", "#63b8ff", "#1a70bc", "#ffffff",
        "#e4e4e8", "#e3ecfa", "#1f4f99", "#d70015", "#8a6100");

    private static readonly IReadOnlyDictionary<string, string> ContextDark = ContextSet(
        "#1c1c1e", "#242426", "#111113", "#f5f5f7", "#98989d", "#3a3a3c", "#63b8ff", "#63b8ff", "#1c1c1e",
        "#2c2c2e", "#1a2a3c", "#a5d6ff", "#ff453a", "#ffd60a");

    private static readonly IReadOnlyDictionary<string, string> CreamFrame = ContextSet(
        "#0d0d0f", "#1e1e20", "#0d0d0f", "#e5e5e7", "#9a9a9e", "#2a2a2c", "#ff6a5c", "#ff6a5c", "#0d0d0f",
        "#2a2a2c", "#1a2a3c", "#a5d6ff", "#ff453a", "#ffd60a");

    private static readonly IReadOnlyDictionary<string, string> CreamCard = ContextSet(
        "#fefdfb", "#f0efec", "#f0efec", "#111111", "#6b6b70", "#e2e0dc", "#c4392b", "#c4392b", "#ffffff",
        "#e6e4df", "#e3ecfa", "#1f4f99", "#b8321f", "#8a6100");

    /// <summary>Verdict's table for the OS light or dark mode (app.css).</summary>
    public static IReadOnlyDictionary<string, string> Verdict(bool dark)
    {
        return dark ? VerdictDark : VerdictLight;
    }

    /// <summary>The set a part of a theme uses: Verdict and System follow the OS mode, Light and Dark do not, and
    /// Cream puts its card set on <c>:root</c> and its frame set on the sidebar.</summary>
    public static ThemeSet SetOf(ThemeBase theme, bool dark, bool sidebar)
    {
        return theme switch
        {
            ThemeBase.Verdict => dark ? ThemeSet.VerdictDark : ThemeSet.VerdictLight,
            ThemeBase.Light => ThemeSet.ContextLight,
            ThemeBase.Dark => ThemeSet.ContextDark,
            ThemeBase.Cream => sidebar ? ThemeSet.CreamFrame : ThemeSet.CreamCard,
            _ => dark ? ThemeSet.ContextDark : ThemeSet.ContextLight,
        };
    }

    /// <summary>Every key's value in a set: Context's sets with the status and pro/con foregrounds of the Verdict
    /// set they sit on; Verdict's sets read back from its tables.</summary>
    public static IReadOnlyDictionary<string, string> KeyValues(ThemeSet set)
    {
        Dictionary<string, string> values = new(StringComparer.Ordinal);
        IReadOnlyDictionary<string, string> template = Template(set);
        IReadOnlyDictionary<string, string>? context = ContextValues(set);
        if (context is not null)
        {
            foreach ((string key, string value) in context)
            {
                values[key] = value;
            }
        }
        else
        {
            values["background"] = template["--bg-window"];
            values["panel"] = template["--bg-surface-subtle"];
            values["frame"] = template["--bg-sidebar"];
            values["text"] = template["--text-primary"];
            values["sidebar-text"] = template["--text-sidebar"];
            values["todo-text"] = template["--text-primary"];
            values["grey"] = template["--text-muted"];
            values["line"] = template["--border-default"];
            values["accent"] = template["--accent-ring"][..7];
            values["accent-strong"] = template["--accent-primary"];
            values["on-accent"] = template["--text-on-accent"];
            values["selected-row"] = template["--bg-nav-active"];
            values["tag-bg"] = template["--bg-badge"];
            values["tag-text"] = template["--text-badge"];
            values["red"] = template["--error-fg"];
            values["yellow"] = template["--conn-missing"];
        }

        foreach (string key in StatusKeys)
        {
            values[key] = template["--status-" + key + "-fg"];
        }

        values["pro"] = template["--pro-fg"];
        values["con"] = template["--con-fg"];
        return values;
    }

    /// <summary>A base's key values as a theme file leaves them out and the editor starts from: the OS light set
    /// (System and Verdict), and for Cream its card set when <paramref name="card"/> is set, else its frame set.
    /// </summary>
    public static IReadOnlyDictionary<string, string> BaseColours(ThemeBase theme, bool card)
    {
        return KeyValues(SetOf(theme, dark: false, sidebar: theme == ThemeBase.Cream && !card));
    }

    /// <summary>The full token table of a set without overrides. Verdict's sets are app.css; Context's sets are
    /// their keys mapped over the Verdict set of the same lightness, keeping its status, pro/con, verified,
    /// connected and shadow colours.</summary>
    public static IReadOnlyDictionary<string, string> Table(ThemeSet set)
    {
        IReadOnlyDictionary<string, string> template = Template(set);
        IReadOnlyDictionary<string, string>? context = ContextValues(set);
        if (context is null)
        {
            return template;
        }

        Dictionary<string, string> tokens = new(template, StringComparer.Ordinal);
        foreach (string key in ThemeColours.ContextKeys)
        {
            Apply(tokens, key, context[key], context["background"], template);
        }

        return tokens;
    }

    /// <summary>The full token table of a set with a theme's overrides: each key with a checked value sets its
    /// tokens; a status or pro/con key also derives its background (12%) and border (40%) over the merged
    /// <c>background</c>; a derived key that follows <c>text</c> moves with it.</summary>
    public static IReadOnlyDictionary<string, string> Tokens(
        ThemeSet set, IReadOnlyDictionary<string, string>? overrides)
    {
        IReadOnlyDictionary<string, string> checkedOverrides = ThemeColours.Checked(overrides);
        IReadOnlyDictionary<string, string> table = Table(set);
        if (checkedOverrides.Count == 0)
        {
            return table;
        }

        IReadOnlyDictionary<string, string> values = KeyValues(set);
        IReadOnlyDictionary<string, string> merged = ThemeColours.Merged(checkedOverrides, values);
        Dictionary<string, string> tokens = new(table, StringComparer.Ordinal);
        bool textChanged = checkedOverrides.ContainsKey(ThemeColours.DerivedSource);
        foreach (string key in ThemeColours.Keys)
        {
            bool follows = textChanged && ThemeColours.Follows(key, values);
            if (checkedOverrides.ContainsKey(key) || follows)
            {
                Apply(tokens, key, merged[key], merged["background"], Template(set));
            }
        }

        return tokens;
    }

    /// <summary>What <c>verdictTheme</c> gets for a base and its overrides (<paramref name="colours"/> on
    /// <c>:root</c>, or for Cream on the sidebar, with <paramref name="cardColours"/> on <c>:root</c>).</summary>
    public static ThemeTokenMaps Resolve(
        ThemeBase theme,
        IReadOnlyDictionary<string, string>? colours,
        IReadOnlyDictionary<string, string>? cardColours)
    {
        return new ThemeTokenMaps(Mode(theme, false, colours, cardColours), Mode(theme, true, colours, cardColours));
    }

    /// <summary>The WCAG 2 contrast ratio of two opaque <c>#rrggbb</c> colours, from 1 to 21.</summary>
    public static double Contrast(string one, string two)
    {
        double a = Luminance(one);
        double b = Luminance(two);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    /// <summary><paramref name="foreground"/> laid over <paramref name="background"/> with the given share, as
    /// opaque <c>#rrggbb</c>.</summary>
    public static string Mix(string foreground, string background, double share)
    {
        char[] result = new char[7];
        result[0] = '#';
        for (int channel = 0; channel < 3; channel++)
        {
            int front = Channel(foreground, channel);
            int back = Channel(background, channel);
            int mixed = (int)Math.Round((front * share) + (back * (1 - share)), MidpointRounding.AwayFromZero);
            string hex = mixed.ToString("x2", CultureInfo.InvariantCulture);
            result[1 + (channel * 2)] = hex[0];
            result[2 + (channel * 2)] = hex[1];
        }

        return new string(result);
    }

    /// <summary>The pairs of <paramref name="tokens"/> below their minimum, with the ratio.</summary>
    public static IReadOnlyList<(ContrastPair Pair, double Ratio)> Failures(IReadOnlyDictionary<string, string> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        List<(ContrastPair, double)> failures = [];
        foreach (ContrastPair pair in Pairs)
        {
            double ratio = Contrast(tokens[pair.Foreground], tokens[pair.Background]);
            if (ratio < pair.Minimum)
            {
                failures.Add((pair, ratio));
            }
        }

        return failures;
    }

    /// <summary>The editor's warnings in English: <see cref="Warnings(ThemeBase, ThemeTokenMaps, Texts)"/> with
    /// <see cref="Texts.English"/>.</summary>
    public static IReadOnlyList<string> Warnings(ThemeBase theme, ThemeTokenMaps maps)
    {
        return Warnings(theme, maps, Texts.English);
    }

    /// <summary>The editor's warnings in the language of <paramref name="texts"/>: one line per pair below its
    /// minimum (the ratio cut, not rounded, to one decimal, in the culture's number format), for each OS mode a
    /// two-mode base shows and for the sidebar of a Cream base. A line is built from app-owned resource texts, token
    /// labels and numbers only. Both languages give the same lines in the same order.</summary>
    public static IReadOnlyList<string> Warnings(ThemeBase theme, ThemeTokenMaps maps, Texts texts)
    {
        ArgumentNullException.ThrowIfNull(maps);
        ArgumentNullException.ThrowIfNull(texts);
        bool twoModes = theme is ThemeBase.Verdict or ThemeBase.System;
        List<string> warnings = [];
        Add(warnings, maps.Light.Root, twoModes ? "ContrastLight" : null, texts);
        if (twoModes)
        {
            Add(warnings, maps.Dark.Root, "ContrastDark", texts);
        }

        if (maps.Light.Sidebar.Count > 0)
        {
            Add(warnings, maps.Light.Sidebar, "ContrastSidebar", texts);
        }

        return warnings;
    }

    /// <summary>The English words a pair's token has in a warning.</summary>
    public static string Label(string token)
    {
        return Label(token, Texts.English);
    }

    /// <summary>The words a pair's token has in a warning, in the language of <paramref name="texts"/>: the text
    /// <c>Token-&lt;name&gt;</c> (the token without its first <c>-</c>), for a status pill its text or background
    /// form with the status name, else the token itself.</summary>
    public static string Label(string token, Texts texts)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(texts);
        if (token.StartsWith("--", StringComparison.Ordinal) && texts.Find("Token" + token[1..]) is { } label)
        {
            return label;
        }

        foreach (string key in StatusKeys)
        {
            if (token == "--status-" + key + "-fg")
            {
                return texts.Format("TokenStatusText", texts.Get("TokenStatus-" + key));
            }

            if (token == "--status-" + key + "-bg")
            {
                return texts.Format("TokenStatusPill", texts.Get("TokenStatus-" + key));
            }
        }

        return token;
    }

    private static void Add(
        List<string> warnings, IReadOnlyDictionary<string, string> tokens, string? place, Texts texts)
    {
        foreach ((ContrastPair pair, double ratio) in Failures(tokens))
        {
            string shown = (Math.Floor(ratio * 10) / 10).ToString("0.0", texts.Culture);
            string needed = pair.Minimum.ToString("0.#", texts.Culture);
            string foreground = Label(pair.Foreground, texts);
            string background = Label(pair.Background, texts);
            warnings.Add(place is null
                ? texts.Format("ContrastWarning", foreground, background, shown, needed)
                : texts.Format("ContrastWarningAt", texts.Get(place), foreground, background, shown, needed));
        }
    }

    private static ThemeModeTokens Mode(
        ThemeBase theme,
        bool dark,
        IReadOnlyDictionary<string, string>? colours,
        IReadOnlyDictionary<string, string>? cardColours)
    {
        if (theme == ThemeBase.Cream)
        {
            return new ThemeModeTokens(
                Tokens(SetOf(theme, dark, sidebar: false), cardColours),
                Tokens(SetOf(theme, dark, sidebar: true), colours));
        }

        return new ThemeModeTokens(
            Tokens(SetOf(theme, dark, sidebar: false), colours),
            new Dictionary<string, string>(StringComparer.Ordinal));
    }

    // Sets the tokens of one key to its value; a status or pro/con key derives its background and border.
    private static void Apply(
        Dictionary<string, string> tokens,
        string key,
        string value,
        string background,
        IReadOnlyDictionary<string, string> template)
    {
        if (key == "accent")
        {
            tokens["--accent-ring"] = value + template["--accent-ring"][7..];
            return;
        }

        if (key is "pro" or "con")
        {
            tokens["--" + key + "-fg"] = value;
            tokens["--" + key + "-bg"] = Mix(value, background, StatusBackgroundShare);
            return;
        }

        if (StatusKeys.Contains(key, StringComparer.Ordinal))
        {
            tokens["--status-" + key + "-fg"] = value;
            tokens["--status-" + key + "-bg"] = Mix(value, background, StatusBackgroundShare);
            tokens["--status-" + key + "-border"] = Mix(value, background, StatusBorderShare);
            return;
        }

        foreach (string token in Mapping[key])
        {
            tokens[token] = value;
        }
    }

    private static IReadOnlyDictionary<string, string> Template(ThemeSet set)
    {
        return set is ThemeSet.VerdictDark or ThemeSet.ContextDark or ThemeSet.CreamFrame ? VerdictDark : VerdictLight;
    }

    private static IReadOnlyDictionary<string, string>? ContextValues(ThemeSet set)
    {
        return set switch
        {
            ThemeSet.ContextLight => ContextLight,
            ThemeSet.ContextDark => ContextDark,
            ThemeSet.CreamFrame => CreamFrame,
            ThemeSet.CreamCard => CreamCard,
            _ => null,
        };
    }

    private static IReadOnlyList<ContrastPair> BuildPairs()
    {
        List<ContrastPair> pairs = [];
        string[] texts = ["--text-primary", "--text-secondary", "--text-muted"];
        string[] backgrounds = ["--bg-window", "--bg-surface", "--bg-surface-subtle", "--bg-sidebar"];
        foreach (string text in texts)
        {
            foreach (string background in backgrounds)
            {
                pairs.Add(new ContrastPair(text, background, 4.5));
            }
        }

        pairs.Add(new ContrastPair("--text-sidebar", "--bg-sidebar", 4.5));
        pairs.Add(new ContrastPair("--text-badge", "--bg-badge", 4.5));
        foreach (string key in StatusKeys)
        {
            pairs.Add(new ContrastPair("--status-" + key + "-fg", "--status-" + key + "-bg", 4.5));
        }

        pairs.Add(new ContrastPair("--pro-fg", "--pro-bg", 4.5));
        pairs.Add(new ContrastPair("--con-fg", "--con-bg", 4.5));
        pairs.Add(new ContrastPair("--error-fg", "--bg-surface", 4.5));
        pairs.Add(new ContrastPair("--verified-fg", "--bg-surface", 4.5));
        pairs.Add(new ContrastPair("--text-on-accent", "--accent-primary", 4.5));
        pairs.Add(new ContrastPair("--text-on-accent", "--accent-primary-hover", 4.5));
        pairs.Add(new ContrastPair("--accent-primary", "--bg-surface", 4.5));
        pairs.Add(new ContrastPair("--border-focus", "--bg-surface", 3.0));
        pairs.Add(new ContrastPair("--border-strong", "--bg-input", 3.0));
        return pairs;
    }

    private static Dictionary<string, string> Table(params string[] values)
    {
        if (values.Length != Names.Count)
        {
            throw new InvalidOperationException("The token table does not match the names.");
        }

        Dictionary<string, string> table = new(StringComparer.Ordinal);
        for (int i = 0; i < values.Length; i++)
        {
            table[Names[i]] = values[i];
        }

        return table;
    }

    // A Context set from the values of its 16 keys without the derived ones; each derived key gets the set's text.
    private static Dictionary<string, string> ContextSet(params string[] values)
    {
        Dictionary<string, string> set = new(StringComparer.Ordinal);
        int at = 0;
        foreach (string key in ThemeColours.ContextKeys)
        {
            set[key] = ThemeColours.IsDerived(key) ? set[ThemeColours.DerivedSource] : values[at++];
        }

        return set;
    }

    private static int Channel(string colour, int channel)
    {
        return int.Parse(colour.AsSpan(1 + (channel * 2), 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }

    private static double Luminance(string colour)
    {
        if (!ThemeColours.IsColour(colour))
        {
            throw new ArgumentException("Not a #rrggbb colour.", nameof(colour));
        }

        double Linear(int channel)
        {
            double value = Channel(colour, channel) / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Linear(0)) + (0.7152 * Linear(1)) + (0.0722 * Linear(2));
    }
}
