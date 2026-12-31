using Verdict.Identity;

namespace Verdict.Requests;

/// <summary>The part of <c>settings.json</c> that belongs to the host: update settings, theme and language. The name
/// and the relay URL are not in it; only <see cref="RequestService.SaveSettings"/> changes those. Immutable.</summary>
public sealed class HostSettings
{
    /// <summary>Throws <see cref="ArgumentException"/> for a language <see cref="VerdictSettings.IsLanguage"/> does
    /// not know.</summary>
    public HostSettings(UpdateSettings updates, string theme, string language)
    {
        ArgumentNullException.ThrowIfNull(updates);
        ArgumentNullException.ThrowIfNull(theme);
        if (!VerdictSettings.IsLanguage(language))
        {
            throw new ArgumentException("The language is not known.", nameof(language));
        }

        Updates = updates;
        Theme = theme;
        Language = language;
    }

    public UpdateSettings Updates { get; }

    public string Theme { get; }

    public string Language { get; }
}
