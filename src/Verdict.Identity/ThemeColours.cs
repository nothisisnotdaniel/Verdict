namespace Verdict.Identity;

/// <summary>
/// The colour keys a theme file can set (docs/themes.md), as in Context's <c>ThemeColours</c>: Context's 16 keys and
/// Verdict's own status and pro/con keys. A key is a name without <c>--</c>; a colour is <c>#rrggbb</c>, written
/// lower-case. <c>sidebar-text</c> and <c>todo-text</c> are derived keys: while a base's own value for one equals its
/// <c>text</c>, the key follows the merged <c>text</c> until it gets a value of its own.
/// </summary>
public static class ThemeColours
{
    /// <summary>The key every derived key follows while it has no value of its own.</summary>
    public const string DerivedSource = "text";

    /// <summary>Context's keys, in its editor's order.</summary>
    public static readonly IReadOnlyList<string> ContextKeys =
    [
        "background", "panel", "frame", "text", "sidebar-text", "todo-text", "grey", "line", "accent", "accent-strong",
        "on-accent", "selected-row", "tag-bg", "tag-text", "red", "yellow",
    ];

    /// <summary>Verdict's own keys: the status pill and pro/con foregrounds. Context drops them when it saves.</summary>
    public static readonly IReadOnlyList<string> VerdictKeys =
    [
        "open", "waiting", "decided", "undecided", "escalated", "reminder", "pro", "con",
    ];

    /// <summary>Every key, in the editor's order: Context's, then Verdict's.</summary>
    public static readonly IReadOnlyList<string> Keys = [.. ContextKeys, .. VerdictKeys];

    /// <summary>The derived keys.</summary>
    public static readonly IReadOnlyList<string> DerivedKeys = ["sidebar-text", "todo-text"];

    /// <summary>Whether <paramref name="key"/> is a derived key.</summary>
    public static bool IsDerived(string key)
    {
        return DerivedKeys.Contains(key, StringComparer.Ordinal);
    }

    /// <summary>Whether <paramref name="value"/> is exactly <c>#rrggbb</c> (hex digits in any case).</summary>
    public static bool IsColour(string? value)
    {
        if (value is null || value.Length != 7 || value[0] != '#')
        {
            return false;
        }

        for (int i = 1; i < 7; i++)
        {
            if (!char.IsAsciiHexDigit(value[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Only the known keys of <paramref name="colours"/> whose value is a colour, lower-cased, in the order
    /// of <see cref="Keys"/>. Never throws; null gives an empty set.</summary>
    public static IReadOnlyDictionary<string, string> Checked(IReadOnlyDictionary<string, string>? colours)
    {
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        if (colours is null)
        {
            return result;
        }

        foreach (string key in Keys)
        {
            if (colours.TryGetValue(key, out string? value) && IsColour(value))
            {
                result[key] = value!.ToLowerInvariant();
            }
        }

        return result;
    }

    /// <summary>The full set a picker starts from: each key's checked value in <paramref name="colours"/>, or else
    /// the base's value in <paramref name="builtIn"/> (which holds every key); a derived key without a value that
    /// follows <c>text</c> in the base takes the merged <c>text</c>.</summary>
    public static IReadOnlyDictionary<string, string> Merged(
        IReadOnlyDictionary<string, string>? colours, IReadOnlyDictionary<string, string> builtIn)
    {
        ArgumentNullException.ThrowIfNull(builtIn);
        IReadOnlyDictionary<string, string> overrides = Checked(colours);
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        foreach (string key in Keys)
        {
            result[key] = overrides.TryGetValue(key, out string? value) ? value : builtIn[key];
        }

        foreach (string key in DerivedKeys)
        {
            if (!overrides.ContainsKey(key) && Follows(key, builtIn))
            {
                result[key] = result[DerivedSource];
            }
        }

        return result;
    }

    /// <summary>The checked colours of <paramref name="colours"/> that differ from the base, so a theme file holds
    /// only what its base does not. A derived key that follows <c>text</c> in the base is kept only when it differs
    /// from the merged <c>text</c>, so one that equals it keeps following.</summary>
    public static IReadOnlyDictionary<string, string> Differing(
        IReadOnlyDictionary<string, string>? colours, IReadOnlyDictionary<string, string> builtIn)
    {
        ArgumentNullException.ThrowIfNull(builtIn);
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        string text = Merged(colours, builtIn)[DerivedSource];
        foreach ((string key, string value) in Checked(colours))
        {
            string start = IsDerived(key) && Follows(key, builtIn) ? text : builtIn[key];
            if (!string.Equals(start, value, StringComparison.Ordinal))
            {
                result[key] = value;
            }
        }

        return result;
    }

    /// <summary>Whether the derived <paramref name="key"/> follows <c>text</c> in <paramref name="builtIn"/>: its
    /// base value equals the base's <c>text</c> (always so for Context's bases).</summary>
    public static bool Follows(string key, IReadOnlyDictionary<string, string> builtIn)
    {
        ArgumentNullException.ThrowIfNull(builtIn);
        return IsDerived(key) && string.Equals(builtIn[key], builtIn[DerivedSource], StringComparison.Ordinal);
    }
}
