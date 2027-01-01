using System.Globalization;
using System.Resources;

namespace Verdict.Desktop;

/// <summary>The texts the app itself shows, in one culture (docs/desktop.md, "Language"): UI strings from
/// <c>Resources/Strings.resx</c> (English) and <c>Strings.de.resx</c> (German), the German form of a fixed text from
/// <c>Resources/Fixed.de.resx</c>, and dates and numbers in the culture's formats. Every lookup names the culture, so
/// no global <see cref="CultureInfo.CurrentUICulture"/> is read or set. Only app-owned texts go in: never peer
/// text.</summary>
internal sealed class Texts
{
    /// <summary>English texts (culture <c>en</c>), for helpers called without a language.</summary>
    public static readonly Texts English = new(CultureInfo.GetCultureInfo("en"));

    private static readonly ResourceManager StringsManager =
        new("Verdict.Desktop.Resources.Strings", typeof(Texts).Assembly);

    private static readonly ResourceManager FixedManager =
        new("Verdict.Desktop.Resources.Fixed", typeof(Texts).Assembly);

    /// <summary>The English file names Identity puts at the start of its messages, each with its
    /// <c>Strings.resx</c> key (docs/desktop.md, "Language").</summary>
    internal static readonly IReadOnlyDictionary<string, string> IdentityFileNames =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["The peer file"] = "IdentityFilePeer",
            ["The settings file"] = "IdentityFileSettings",
            ["The request file"] = "IdentityFileRequest",
            ["The request file copy"] = "IdentityFileRequestCopy",
            ["The outbox file"] = "IdentityFileOutbox",
            ["The commit file"] = "IdentityFileCommit",
            ["The invite file"] = "IdentityFileInvite",
            ["The theme file"] = "IdentityFileTheme",
            ["The lock file"] = "IdentityFileLock",
            ["The log file"] = "IdentityFileLog",
            ["The pushed file"] = "IdentityFilePushed",
            ["The status file"] = "IdentityFileStatus",
            ["A key file"] = "IdentityFileKey",
            ["The folder"] = "IdentityFileFolder",
        };

    /// <summary>The English endings Identity adds to a file name, each with its <c>Strings.resx</c> key (the text
    /// has <c>{0}</c> for the file name).</summary>
    internal static readonly IReadOnlyDictionary<string, string> IdentityEndings =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["is a link"] = "IdentityEndingLink",
            ["is not valid"] = "IdentityEndingInvalid",
            ["is missing"] = "IdentityEndingMissing",
            ["is gone"] = "IdentityEndingGone",
            ["is not a regular file"] = "IdentityEndingNotRegular",
            ["is not a folder"] = "IdentityEndingNotFolder",
            ["is owned by another user"] = "IdentityEndingOtherOwner",
            ["grants access to group or others"] = "IdentityEndingOpenToOthers",
            ["could not be opened"] = "IdentityEndingNotOpened",
            ["could not be checked"] = "IdentityEndingNotChecked",
            ["is too large"] = "IdentityEndingTooLarge",
            ["does not have 32 bytes"] = "IdentityEndingNot32",
        };

    private readonly CultureInfo culture;

    /// <summary>Texts in <paramref name="culture"/>: German for any <c>de</c> culture, English for every other one;
    /// dates and numbers in <paramref name="culture"/>'s formats.</summary>
    public Texts(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        this.culture = culture;
    }

    /// <summary>The culture of the texts, dates and numbers.</summary>
    public CultureInfo Culture => culture;

    /// <summary>True when the texts are German.</summary>
    public bool German => string.Equals(culture.TwoLetterISOLanguageName, "de", StringComparison.Ordinal);

    /// <summary>The UI string <paramref name="key"/>; the key itself when no resource has it.</summary>
    public string Get(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return StringsManager.GetString(key, culture) ?? key;
    }

    /// <summary>The UI string <paramref name="key"/>, or null when no resource has it: for a text that only some
    /// keys have, so a missing one never shows its resource name.</summary>
    public string? Find(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return StringsManager.GetString(key, culture);
    }

    /// <summary>The UI string <paramref name="key"/> with its <c>{n}</c> placeholders filled in this culture.</summary>
    public string Format(string key, params object?[] args)
    {
        return string.Format(culture, Get(key), args);
    }

    /// <summary>"<paramref name="one"/>" for 1, else "<paramref name="many"/>" with the count (both keys take the
    /// count as <c>{0}</c>).</summary>
    public string Count(int count, string one, string many)
    {
        return Format(count == 1 ? one : many, Number(count));
    }

    /// <summary>The German form of a fixed app text (a VerdictApp constant or a fixed exception message) when the
    /// texts are German and <c>Fixed.de.resx</c> has it; else the text as given. Null stays null.</summary>
    public string? Fixed(string? text)
    {
        if (text is null || !German)
        {
            return text;
        }

        return FixedManager.GetString(text, culture) ?? IdentityMessage(text) ?? text;
    }

    // "<known file name> <known ending>." (Identity's messages built by concatenation) in German; null for any
    // other text, so a peer's text never matches.
    private string? IdentityMessage(string text)
    {
        if (!text.EndsWith('.'))
        {
            return null;
        }

        string body = text[..^1];
        foreach ((string name, string nameKey) in IdentityFileNames)
        {
            if (!body.StartsWith(name + " ", StringComparison.Ordinal))
            {
                continue;
            }

            string ending = body[(name.Length + 1)..];
            if (IdentityEndings.TryGetValue(ending, out string? endingKey))
            {
                return Format(endingKey, Get(nameKey));
            }
        }

        return null;
    }

    /// <summary>The local time of <paramref name="time"/>'s zone in this culture's short date and short time
    /// (<c>"g"</c>).</summary>
    public string Date(DateTimeOffset at, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        return TimeZoneInfo.ConvertTime(at, time.LocalTimeZone).ToString("g", culture);
    }

    /// <summary>A whole number in this culture's format.</summary>
    public string Number(int value)
    {
        return value.ToString("N0", culture);
    }

    /// <summary>A whole number in this culture's format.</summary>
    public string Number(long value)
    {
        return value.ToString("N0", culture);
    }
}
