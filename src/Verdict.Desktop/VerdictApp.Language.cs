using System.Globalization;
using Verdict.Identity;

namespace Verdict.Desktop;

/// <summary>The language of the app's own texts (docs/desktop.md, "Language"): <c>system</c> follows
/// <see cref="VerdictAppOptions.SystemCulture"/> (German when its language is <c>de</c>, else English; dates and
/// numbers in the system culture), <c>en</c> uses the culture <c>en</c>, <c>de</c> the culture <c>de-DE</c>.</summary>
internal sealed partial class VerdictApp
{
    /// <summary>The language setting: <c>system</c>, <c>en</c> or <c>de</c>.</summary>
    public string Language
    {
        get
        {
            lock (gate)
            {
                return settings.Language;
            }
        }
    }

    /// <summary>The texts of the current language; a new instance after each language change.</summary>
    public Texts Texts => texts;

    /// <summary>The texts the language setting <paramref name="language"/> gives on a system with
    /// <paramref name="system"/>.</summary>
    public static Texts TextsOf(string language, CultureInfo system)
    {
        ArgumentNullException.ThrowIfNull(system);
        return language switch
        {
            VerdictSettings.LanguageEnglish => new Texts(CultureInfo.GetCultureInfo("en")),
            VerdictSettings.LanguageGerman => new Texts(CultureInfo.GetCultureInfo("de-DE")),
            _ => new Texts(system),
        };
    }

    /// <summary>Saves the language (<c>system</c>, <c>en</c> or <c>de</c>) in settings.json and applies it at once:
    /// null, <see cref="LanguageRefused"/> for another value (nothing saved), or <see cref="SaveFailed"/> (the old
    /// language stays). Fires <see cref="Changed"/> after a change.</summary>
    public string? SetLanguage(string language)
    {
        if (!VerdictSettings.IsLanguage(language))
        {
            return LanguageRefused;
        }

        lock (gate)
        {
            if (string.Equals(settings.Language, language, StringComparison.Ordinal))
            {
                return null;
            }

            VerdictSettings next = new(settings.Name, settings.RelayUrl, settings.Updates, settings.Theme, language);
            try
            {
                settingsStore.Save(next);
            }
            catch (Exception error) when (IsStoreError(error))
            {
                return SaveFailed;
            }

            settings = next;
            texts = TextsFor(language);
        }

        RaiseChanged();
        return null;
    }

    private Texts TextsFor(string language)
    {
        return TextsOf(language, systemCulture);
    }
}
