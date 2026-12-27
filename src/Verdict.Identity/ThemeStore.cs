using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Verdict.Core.Identity;
using Verdict.Native;

namespace Verdict.Identity;

/// <summary>The base of a theme (docs/themes.md): Verdict (the mockup palette, following the OS), and Context's
/// System, Light, Dark and Cream.</summary>
public enum ThemeBase
{
    Verdict,
    System,
    Light,
    Dark,
    Cream,
}

/// <summary>The stored names of <see cref="ThemeBase"/>.</summary>
public static class ThemeBases
{
    /// <summary>The bases, in the order Settings shows them.</summary>
    public static readonly IReadOnlyList<ThemeBase> All =
        [ThemeBase.Verdict, ThemeBase.System, ThemeBase.Light, ThemeBase.Dark, ThemeBase.Cream];

    /// <summary>The fixed lower-case name (<c>verdict</c>, <c>system</c>, ...).</summary>
    public static string Name(ThemeBase theme)
    {
        return theme switch
        {
            ThemeBase.Verdict => "verdict",
            ThemeBase.Light => "light",
            ThemeBase.Dark => "dark",
            ThemeBase.Cream => "cream",
            _ => "system",
        };
    }

    /// <summary>The base a stored name gives: exactly a lower-case name; anything else is System.</summary>
    public static ThemeBase Parse(string? stored)
    {
        return stored switch
        {
            "verdict" => ThemeBase.Verdict,
            "light" => ThemeBase.Light,
            "dark" => ThemeBase.Dark,
            "cream" => ThemeBase.Cream,
            _ => ThemeBase.System,
        };
    }
}

/// <summary>A theme file as read (docs/themes.md): its slug, its raw name (never cleaned; the pages clean it where
/// they show it), its base and the checked colours that differ from the base (<see cref="CardColours"/> only for a
/// Cream base, else empty).</summary>
public sealed class CustomTheme
{
    public CustomTheme(
        string slug,
        string name,
        ThemeBase baseTheme,
        IReadOnlyDictionary<string, string> colours,
        IReadOnlyDictionary<string, string> cardColours)
    {
        Slug = slug;
        Name = name;
        Base = baseTheme;
        Colours = colours;
        CardColours = cardColours;
    }

    public string Slug { get; }

    public string Name { get; }

    public ThemeBase Base { get; }

    public IReadOnlyDictionary<string, string> Colours { get; }

    public IReadOnlyDictionary<string, string> CardColours { get; }

    public override string ToString()
    {
        return nameof(CustomTheme);
    }
}

/// <summary>
/// The custom themes (docs/themes.md), in Context's format so a file can be copied between the two apps: one file
/// <c>themes/&lt;slug&gt;.json</c> per theme, <c>{"name":…,"base":…,"colours":{…}}</c> plus
/// <c>"cardColours":{…}</c> for a Cream base, holding only the colours that differ from the base. Reading is strict
/// about the file (a regular owner-only file of at most 16 KiB, one JSON object without duplicate properties, a
/// name) and tolerant about the content (an unknown base is System; unknown keys and bad colours are dropped). Writes
/// go to an owner-only temp file that is moved into place.
/// </summary>
public sealed class ThemeStore
{
    /// <summary>The folder below the data folder.</summary>
    public const string FolderName = "themes";

    /// <summary>The largest theme file read or written.</summary>
    public const int MaxBytes = 16 * 1024;

    /// <summary>The most themes listed.</summary>
    public const int MaxThemes = 50;

    /// <summary>The most folder entries one listing looks at.</summary>
    public const int MaxScanned = 1000;

    /// <summary>The longest name, after trimming.</summary>
    public const int MaxNameLength = 60;

    /// <summary>The longest slug.</summary>
    public const int MaxSlugLength = 40;

    private const string Extension = ".json";
    private const string NameKey = "name";
    private const string BaseKey = "base";
    private const string ColoursKey = "colours";
    private const string CardColoursKey = "cardColours";
    private const string What = "The theme file";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string folder;
    private readonly Func<ThemeBase, bool, IReadOnlyDictionary<string, string>> builtIn;
    private readonly uint? owner;
    private readonly NativePlatform platform;

    /// <param name="root">The data folder.</param>
    /// <param name="builtIn">Every key's value in a base (and, for Cream, its card set when the flag is set): what
    /// a written file leaves out.</param>
    public ThemeStore(string root, Func<ThemeBase, bool, IReadOnlyDictionary<string, string>> builtIn)
        : this(root, builtIn, NativeFile.EffectiveUser(), NativePlatform.Current)
    {
    }

    /// <param name="owner">The uid that must own the folder and files (tests pass another one); null on
    /// Windows.</param>
    internal ThemeStore(
        string root,
        Func<ThemeBase, bool, IReadOnlyDictionary<string, string>> builtIn,
        uint? owner,
        NativePlatform platform)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(builtIn);
        folder = Path.Combine(root, FolderName);
        this.builtIn = builtIn;
        this.owner = owner;
        this.platform = platform;
    }

    /// <summary>The themes folder.</summary>
    public string Folder => folder;

    /// <summary>Whether <paramref name="slug"/> is 1 to 40 of <c>a-z0-9</c> in runs joined by single <c>-</c>.
    /// </summary>
    public static bool IsSlug(string? slug)
    {
        if (string.IsNullOrEmpty(slug) || slug.Length > MaxSlugLength || slug[0] == '-' || slug[^1] == '-')
        {
            return false;
        }

        for (int i = 0; i < slug.Length; i++)
        {
            char c = slug[i];
            bool ok = char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || (c == '-' && slug[i - 1] != '-');
            if (!ok)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The trimmed name when it is 1 to <see cref="MaxNameLength"/> characters, else null.</summary>
    public static string? CheckedName(string? name)
    {
        string trimmed = (name ?? string.Empty).Trim();
        return trimmed.Length is >= 1 and <= MaxNameLength ? trimmed : null;
    }

    /// <summary>The slug of <paramref name="name"/>: lower-case <c>a-z0-9</c>, every other run becomes one
    /// <c>-</c>, trimmed of <c>-</c>, at most <see cref="MaxSlugLength"/> characters; <c>theme</c> when nothing is
    /// left.</summary>
    public static string SlugOf(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        StringBuilder slug = new();
        foreach (char raw in name.ToLowerInvariant())
        {
            if (char.IsAsciiLetterLower(raw) || char.IsAsciiDigit(raw))
            {
                slug.Append(raw);
            }
            else if (slug.Length > 0 && slug[^1] != '-')
            {
                slug.Append('-');
            }
        }

        string cut = Cut(slug.ToString(), MaxSlugLength);
        return cut.Length > 0 ? cut : "theme";
    }

    /// <summary>The theme held in <paramref name="bytes"/> (a theme file's or a preset's content), or null when the
    /// slug is not valid, or the bytes are over <see cref="MaxBytes"/>, not one JSON object, hold a duplicate
    /// property or have no name that is left once cleaned to one line. Never throws.</summary>
    public static CustomTheme? Parse(string? slug, ReadOnlySpan<byte> bytes)
    {
        if (!IsSlug(slug) || bytes.Length > MaxBytes)
        {
            return null;
        }

        JsonObject document;
        try
        {
            ReadOnlySpan<byte> json = bytes;
            if (json.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            {
                json = json[3..];
            }

            JsonDocumentOptions options = new() { AllowDuplicateProperties = false };
            if (JsonNode.Parse(json, documentOptions: options) is not JsonObject parsed)
            {
                return null;
            }

            document = parsed;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }

        string? name = StringOf(document, NameKey);
        if (name is null || IsBlank(name))
        {
            return null;
        }

        ThemeBase baseTheme = ThemeBases.Parse(StringOf(document, BaseKey));
        IReadOnlyDictionary<string, string> colours = ColoursOf(document, ColoursKey);
        IReadOnlyDictionary<string, string> cardColours = baseTheme == ThemeBase.Cream
            ? ColoursOf(document, CardColoursKey)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        return new CustomTheme(slug!, name, baseTheme, colours, cardColours);
    }

    /// <summary>The themes that can be read, sorted by name (ignoring case, then ordinal, then slug), at most
    /// <see cref="MaxThemes"/>. Looks at no more than <see cref="MaxScanned"/> entries and never at a dot file (the
    /// temp files are dot files). Never throws: a folder that cannot be read lists what was read so far.</summary>
    public IReadOnlyList<CustomTheme> List()
    {
        List<CustomTheme> themes = [];
        try
        {
            if (!OwnerOnlyFile.Exists(folder))
            {
                return themes;
            }

            OwnerOnlyFile.PrepareFolder(folder, owner, platform);
            foreach (string slug in Candidates(Directory.EnumerateFileSystemEntries(folder)))
            {
                if (ReadFile(slug) is { } theme)
                {
                    themes.Add(theme);
                }
            }
        }
        catch (Exception error) when (IsFileError(error))
        {
            // What was read so far is listed.
        }

        return themes
            .OrderBy(theme => theme.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(theme => theme.Name, StringComparer.Ordinal)
            .ThenBy(theme => theme.Slug, StringComparer.Ordinal)
            .Take(MaxThemes)
            .ToList();
    }

    /// <summary>The theme <paramref name="slug"/>, or null for a bad slug, a missing file, a link, a file of another
    /// owner or open to group or others, one over <see cref="MaxBytes"/>, or content <see cref="Parse"/> refuses.
    /// Never throws.</summary>
    public CustomTheme? Read(string? slug)
    {
        if (!IsSlug(slug))
        {
            return null;
        }

        try
        {
            if (!OwnerOnlyFile.Exists(folder))
            {
                return null;
            }

            OwnerOnlyFile.PrepareFolder(folder, owner, platform);
        }
        catch (Exception error) when (IsFileError(error))
        {
            return null;
        }

        return ReadFile(slug!);
    }

    /// <summary>Writes a new theme named <paramref name="name"/> under a free slug made from it (<c>-2</c>,
    /// <c>-3</c>, … when taken, within 40 characters), holding only the colours that differ from
    /// <paramref name="baseTheme"/>. Throws <see cref="ArgumentException"/> (nothing written) for a name that is not
    /// 1 to <see cref="MaxNameLength"/> characters after trimming, and <see cref="IOException"/>,
    /// <see cref="UnauthorizedAccessException"/> or <see cref="IdentityException"/> when it cannot be written.
    /// </summary>
    public CustomTheme Create(
        string name,
        ThemeBase baseTheme,
        IReadOnlyDictionary<string, string>? colours,
        IReadOnlyDictionary<string, string>? cardColours)
    {
        string trimmed = CheckedName(name) ?? throw new ArgumentException("Not a theme name.", nameof(name));
        string stem = SlugOf(trimmed);
        for (int n = 1; n <= 1000; n++)
        {
            string suffix = n == 1 ? string.Empty : "-" + n.ToString(CultureInfo.InvariantCulture);
            string slug = Cut(stem, MaxSlugLength - suffix.Length) + suffix;
            if (!IsSlug(slug) || OwnerOnlyFile.Exists(PathOf(slug)))
            {
                continue;
            }

            CustomTheme theme = Theme(slug, trimmed, baseTheme, colours, cardColours);
            if (Write(theme, overwrite: false))
            {
                return theme;
            }
        }

        throw new IOException("No free theme file name.");
    }

    /// <summary>Writes the theme <paramref name="slug"/> anew with <paramref name="name"/>, its base and only the
    /// colours that differ from it. Throws <see cref="ArgumentException"/> (nothing written) for a bad slug or name,
    /// otherwise like <see cref="Create"/>.</summary>
    public CustomTheme Save(
        string slug,
        string name,
        ThemeBase baseTheme,
        IReadOnlyDictionary<string, string>? colours,
        IReadOnlyDictionary<string, string>? cardColours)
    {
        if (!IsSlug(slug))
        {
            throw new ArgumentException("Not a theme slug.", nameof(slug));
        }

        string trimmed = CheckedName(name) ?? throw new ArgumentException("Not a theme name.", nameof(name));
        CustomTheme theme = Theme(slug, trimmed, baseTheme, colours, cardColours);
        Write(theme, overwrite: true);
        return theme;
    }

    /// <summary>Gives the theme <paramref name="slug"/> the name <paramref name="name"/>; its slug, base and colours
    /// stay. Throws <see cref="ArgumentException"/> for a bad slug or name and <see cref="FileNotFoundException"/>
    /// when the theme cannot be read (nothing written in both), otherwise like <see cref="Create"/>.</summary>
    public CustomTheme Rename(string slug, string name)
    {
        if (!IsSlug(slug))
        {
            throw new ArgumentException("Not a theme slug.", nameof(slug));
        }

        string trimmed = CheckedName(name) ?? throw new ArgumentException("Not a theme name.", nameof(name));
        CustomTheme old = Read(slug) ?? throw new FileNotFoundException("No such theme.");
        return Save(slug, trimmed, old.Base, old.Colours, old.CardColours);
    }

    /// <summary>Deletes the theme file <paramref name="slug"/> and nothing else. Throws
    /// <see cref="ArgumentException"/> for a bad slug and <see cref="FileNotFoundException"/> when no file or link
    /// is there (a folder is never deleted).</summary>
    public void Delete(string slug)
    {
        if (!IsSlug(slug))
        {
            throw new ArgumentException("Not a theme slug.", nameof(slug));
        }

        string path = PathOf(slug);
        if (!OwnerOnlyFile.Exists(path) || Directory.Exists(path))
        {
            throw new FileNotFoundException("No such theme.");
        }

        File.Delete(path);
    }

    /// <summary>The slugs of the theme files among the first <see cref="MaxScanned"/> folder entries: a name
    /// <c>&lt;slug&gt;.json</c> that is no dot file. Never looks at a later entry.</summary>
    internal static IEnumerable<string> Candidates(IEnumerable<string> entries)
    {
        foreach (string path in entries.Take(MaxScanned))
        {
            string file = Path.GetFileName(path);
            if (file.StartsWith('.') || !file.EndsWith(Extension, StringComparison.Ordinal))
            {
                continue;
            }

            string slug = file[..^Extension.Length];
            if (IsSlug(slug))
            {
                yield return slug;
            }
        }
    }

    private static bool IsFileError(Exception error)
    {
        return error is IdentityException or IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException;
    }

    // Blank once cleaned to one line: only spaces, tabs and line breaks (the cleaning turns every other control
    // character into a visible placeholder).
    private static bool IsBlank(string name)
    {
        foreach (char c in name)
        {
            bool blank = c is ' ' or '\t' or '\n' or '\r' || (char.IsWhiteSpace(c) && c > '\u009f');
            if (!blank)
            {
                return false;
            }
        }

        return true;
    }

    // At most length characters, without a trailing '-'.
    private static string Cut(string slug, int length)
    {
        return (slug.Length > length ? slug[..length] : slug).Trim('-');
    }

    private static IReadOnlyDictionary<string, string> ColoursOf(JsonObject document, string key)
    {
        Dictionary<string, string> raw = new(StringComparer.Ordinal);
        if (document.TryGetPropertyValue(key, out JsonNode? node) && node is JsonObject section)
        {
            foreach (KeyValuePair<string, JsonNode?> pair in section)
            {
                if (pair.Value is JsonValue value && value.GetValueKind() == JsonValueKind.String)
                {
                    raw[pair.Key] = value.GetValue<string>();
                }
            }
        }

        return ThemeColours.Checked(raw);
    }

    private static string? StringOf(JsonObject document, string key)
    {
        return document.TryGetPropertyValue(key, out JsonNode? node) && node is JsonValue value
            && value.GetValueKind() == JsonValueKind.String
            ? value.GetValue<string>()
            : null;
    }

    private static JsonObject Object(IReadOnlyDictionary<string, string> colours)
    {
        JsonObject result = [];
        foreach ((string key, string value) in ThemeColours.Checked(colours))
        {
            result[key] = value;
        }

        return result;
    }

    // Reads the file of a checked slug once the folder is checked.
    private CustomTheme? ReadFile(string slug)
    {
        if (!IsSlug(slug))
        {
            return null;
        }

        byte[] bytes;
        try
        {
            bytes = OwnerOnlyFile.Read(
                PathOf(slug), What, 1, MaxBytes, What + " is not valid.", owner, platform);
        }
        catch (Exception error) when (IsFileError(error))
        {
            return null;
        }

        return Parse(slug, bytes);
    }

    // The theme as it is written: only the checked colours that differ from the base, card colours only for Cream.
    private CustomTheme Theme(
        string slug,
        string name,
        ThemeBase baseTheme,
        IReadOnlyDictionary<string, string>? colours,
        IReadOnlyDictionary<string, string>? cardColours)
    {
        return new CustomTheme(
            slug,
            name,
            baseTheme,
            ThemeColours.Differing(colours, builtIn(baseTheme, false)),
            baseTheme == ThemeBase.Cream
                ? ThemeColours.Differing(cardColours, builtIn(baseTheme, true))
                : new Dictionary<string, string>(StringComparer.Ordinal));
    }

    // Writes the theme to an owner-only temp file (a dot file, so no listing reads it) and moves it into place;
    // false (nothing written) when overwrite is off and a file appeared meanwhile.
    private bool Write(CustomTheme theme, bool overwrite)
    {
        JsonObject document = new()
        {
            [NameKey] = theme.Name,
            [BaseKey] = ThemeBases.Name(theme.Base),
            [ColoursKey] = Object(theme.Colours),
        };
        if (theme.Base == ThemeBase.Cream)
        {
            document[CardColoursKey] = Object(theme.CardColours);
        }

        byte[] bytes = Utf8NoBom.GetBytes(document.ToJsonString(WriteOptions) + "\n");
        if (bytes.Length > MaxBytes)
        {
            throw new IOException("The theme file would be too large.");
        }

        OwnerOnlyFile.PrepareFolder(folder, owner, platform);
        string temporary = Path.Combine(folder, "." + theme.Slug + Extension + ".new");
        File.Delete(temporary);
        try
        {
            KeyStore.CreateOwnerOnly(temporary, bytes);
            string path = PathOf(theme.Slug);
            if (!overwrite && OwnerOnlyFile.Exists(path))
            {
                return false;
            }

            File.Move(temporary, path, overwrite);
            return true;
        }
        catch (IOException) when (!overwrite && OwnerOnlyFile.Exists(PathOf(theme.Slug)))
        {
            return false;
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private string PathOf(string slug)
    {
        return Path.Combine(folder, slug + Extension);
    }
}
