using System.Text.Json;
using Verdict.Core.Identity;
using Verdict.Core.Messages;
using Verdict.Native;

namespace Verdict.Identity;

/// <summary>The instance's own display name, relay URL, update settings, theme choice and language.</summary>
public sealed class VerdictSettings
{
    /// <summary>The theme of a new install and of a version 1 or 2 file: the Verdict palette.</summary>
    public const string DefaultTheme = "verdict";

    /// <summary>The language of a new install and of a version 1 to 3 file: the system's (docs/desktop.md,
    /// "Language").</summary>
    public const string LanguageSystem = "system";

    /// <summary>English, whatever the system's language.</summary>
    public const string LanguageEnglish = "en";

    /// <summary>German, whatever the system's language.</summary>
    public const string LanguageGerman = "de";

    public VerdictSettings(string name, string? relayUrl)
        : this(name, relayUrl, UpdateSettings.Default)
    {
    }

    public VerdictSettings(string name, string? relayUrl, UpdateSettings updates)
        : this(name, relayUrl, updates, DefaultTheme)
    {
    }

    public VerdictSettings(string name, string? relayUrl, UpdateSettings updates, string theme)
        : this(name, relayUrl, updates, theme, LanguageSystem)
    {
    }

    /// <summary>Throws <see cref="ArgumentException"/> for a language <see cref="IsLanguage"/> refuses.</summary>
    public VerdictSettings(string name, string? relayUrl, UpdateSettings updates, string theme, string language)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(updates);
        ArgumentNullException.ThrowIfNull(theme);
        if (!IsLanguage(language))
        {
            throw new ArgumentException("The language is not valid.", nameof(language));
        }

        Name = name;
        RelayUrl = relayUrl;
        Updates = updates;
        Theme = theme;
        Language = language;
    }

    /// <summary>The own display name ("" until the user sets one).</summary>
    public string Name { get; }

    /// <summary>The relay URL, or null until the user sets one.</summary>
    public string? RelayUrl { get; }

    /// <summary>Whether, from which channel and how often the desktop app updates itself (docs/update.md).</summary>
    public UpdateSettings Updates { get; }

    /// <summary>The stored theme choice (<c>appearance.theme</c>, docs/themes.md), kept as written: the desktop reads
    /// a value it does not know as System.</summary>
    public string Theme { get; }

    /// <summary>The language setting: <see cref="LanguageSystem"/>, <see cref="LanguageEnglish"/> or
    /// <see cref="LanguageGerman"/>.</summary>
    public string Language { get; }

    /// <summary>True for <c>system</c>, <c>en</c> and <c>de</c> (compared ordinally).</summary>
    public static bool IsLanguage(string? language)
    {
        return language is LanguageSystem or LanguageEnglish or LanguageGerman;
    }
}

/// <summary>The update settings (docs/update.md): on or off, the channel (<see cref="Release"/>,
/// <see cref="Develop"/>, or null for the channel of the running build) and the hours between checks.</summary>
public sealed class UpdateSettings
{
    public const string Release = "release";
    public const string Develop = "develop";
    public const int MinIntervalHours = 1;
    public const int MaxIntervalHours = 168;
    public const int DefaultIntervalHours = 24;

    /// <summary>On, the channel of the running build, every 24 hours: what a version 1 file and no file give.</summary>
    public static readonly UpdateSettings Default = new(true, null, DefaultIntervalHours);

    /// <summary>Throws <see cref="ArgumentException"/> for a value <see cref="IsValid"/> refuses.</summary>
    public UpdateSettings(bool enabled, string? channel, int intervalHours)
    {
        if (!IsValid(channel, intervalHours))
        {
            throw new ArgumentException("The update settings are not valid.");
        }

        Enabled = enabled;
        Channel = channel;
        IntervalHours = intervalHours;
    }

    public bool Enabled { get; }

    /// <summary><see cref="Release"/>, <see cref="Develop"/>, or null: the channel of the running build.</summary>
    public string? Channel { get; }

    /// <summary>Hours between checks, <see cref="MinIntervalHours"/> to <see cref="MaxIntervalHours"/>.</summary>
    public int IntervalHours { get; }

    /// <summary>True for a known channel (or null) and an interval of 1 to 168 hours.</summary>
    public static bool IsValid(string? channel, int intervalHours)
    {
        return channel is null or Release or Develop
            && intervalHours >= MinIntervalHours
            && intervalHours <= MaxIntervalHours;
    }

    /// <summary>True when both hold the same three values.</summary>
    public bool SameAs(UpdateSettings other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Enabled == other.Enabled
            && string.Equals(Channel, other.Channel, StringComparison.Ordinal)
            && IntervalHours == other.IntervalHours;
    }
}

/// <summary>Keeps <see cref="VerdictSettings"/> in <c>settings.json</c> in the data folder (docs/desktop.md):
/// <c>{"version":4,"name":"…","relayUrl":"…"|null,"updates":{"enabled":true,"channel":"release"|"develop"|null,
/// "intervalHours":24},"appearance":{"theme":"…"},"language":"system"|"en"|"de"}</c>, read and written like
/// <c>peers.json</c> (<see cref="JsonFile"/>). A version 1 file (no <c>updates</c>) loads with
/// <see cref="UpdateSettings.Default"/>, a version 1 or 2 file (no <c>appearance</c>) with the theme
/// <see cref="VerdictSettings.DefaultTheme"/>, and a version 1 to 3 file (no <c>language</c>) with the language
/// <see cref="VerdictSettings.LanguageSystem"/>; the first save over any of them keeps it as <c>settings.v1.json</c>,
/// <c>settings.v2.json</c> or <c>settings.v3.json</c> (owner-only, never over an existing one). The desktop checks
/// the values before it saves them.</summary>
public sealed class SettingsStore
{
    public const string FileName = "settings.json";

    /// <summary>The copy of a version 1 file, kept by the first save that writes version 2.</summary>
    public const string Version1FileName = "settings.v1.json";

    /// <summary>The copy of a version 2 file, kept by the first save that writes version 3.</summary>
    public const string Version2FileName = "settings.v2.json";

    /// <summary>The copy of a version 3 file, kept by the first save that writes version 4.</summary>
    public const string Version3FileName = "settings.v3.json";

    private const long MaxFileBytes = 64 * 1024;

    private readonly JsonFile file;
    private readonly string version1Path;
    private readonly string version2Path;
    private readonly string version3Path;

    /// <summary>Called with the file name before <c>settings.json</c> is written (tests let it throw to stand for a
    /// disk that refuses the write).</summary>
    internal Action<string>? BeforeWrite { get; set; }

    public SettingsStore(string folder)
        : this(folder, NativeFile.EffectiveUser(), NativePlatform.Current)
    {
    }

    /// <param name="owner">The uid that must own the folder and file (tests pass another one); null on
    /// Windows.</param>
    internal SettingsStore(string folder, uint? owner, NativePlatform platform)
    {
        file = new JsonFile(folder, FileName, "The settings file", MaxFileBytes, owner, platform);
        version1Path = Path.Combine(folder, Version1FileName);
        version2Path = Path.Combine(folder, Version2FileName);
        version3Path = Path.Combine(folder, Version3FileName);
    }

    /// <summary>The saved settings, or an empty name, no relay and the update defaults when there is no file. Throws
    /// <see cref="IdentityException"/> for a file that is not valid or not a regular owner-only file.</summary>
    public VerdictSettings Load()
    {
        VerdictSettings loaded = new("", null);
        file.Load(bytes => loaded = bytes is null ? loaded : Parse(bytes).Settings);
        return loaded;
    }

    /// <summary>The settings as they are on disk now when the bytes differ from those this store last loaded or
    /// saved, else null (also when there is no file: the settings in memory stay). Throws as <see cref="Load"/>
    /// does.</summary>
    public VerdictSettings? LoadIfChanged()
    {
        VerdictSettings? loaded = null;
        if (file.ReadOrNull() is null)
        {
            file.NoteMissing();
            return null;
        }

        file.LoadIfChanged(bytes => loaded = Parse(bytes!).Settings);

        return loaded;
    }

    /// <summary>Makes the next <see cref="LoadIfChanged"/> read the file as new, because the caller refuses its
    /// content; returns the exception to throw, the one of a file that is not valid.</summary>
    public IdentityException Refuse()
    {
        file.Forget();
        return new IdentityException(file.Invalid);
    }

    /// <summary>The cheap check for a change by another program (size and write time).</summary>
    public bool LooksChanged => file.LooksChanged;

    /// <summary>Writes version 4. When the file there is a valid version 1, 2 or 3 file and no copy of that version
    /// (<c>settings.v1.json</c>, <c>settings.v2.json</c> or <c>settings.v3.json</c>) exists, the old file is first
    /// copied there owner-only; a failed copy fails the save.</summary>
    public void Save(VerdictSettings settings)
    {
        using IdentityLock held = file.Lock();
        Save(held, settings);
    }

    /// <summary>As <see cref="Save(VerdictSettings)"/>, with the identity lock of the folder already taken.</summary>
    public void Save(PeerStore.PeerLock held, VerdictSettings settings)
    {
        Save(file.LockOf(held), settings);
    }

    private void Save(IdentityLock held, VerdictSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 4);
            writer.WriteString("name", settings.Name);
            StrictJson.WriteStringOrNull(writer, "relayUrl", settings.RelayUrl);
            writer.WriteStartObject("updates");
            writer.WriteBoolean("enabled", settings.Updates.Enabled);
            StrictJson.WriteStringOrNull(writer, "channel", settings.Updates.Channel);
            writer.WriteNumber("intervalHours", settings.Updates.IntervalHours);
            writer.WriteEndObject();
            writer.WriteStartObject("appearance");
            writer.WriteString("theme", settings.Theme);
            writer.WriteEndObject();
            writer.WriteString("language", settings.Language);
            writer.WriteEndObject();
        }

        KeepOldVersion(held);
        BeforeWrite?.Invoke(FileName);
        file.Write(held, buffer.ToArray());
    }

    private void KeepOldVersion(IdentityLock held)
    {
        byte[]? old;
        long version;
        try
        {
            old = file.ReadOrNull();
            if (old is null)
            {
                return;
            }

            version = Parse(old).Version;
        }
        catch (IdentityException)
        {
            // A file that cannot be read or is not valid is replaced as before: there is no older file to keep.
            return;
        }

        string? copy = version switch
        {
            1 => version1Path,
            2 => version2Path,
            3 => version3Path,
            _ => null,
        };
        if (copy is null || OwnerOnlyFile.Exists(copy))
        {
            return;
        }

        held.Write(Path.GetFileName(copy), old, overwrite: false);
    }

    private (VerdictSettings Settings, long Version) Parse(byte[] bytes)
    {
        try
        {
            return StrictJson.Parse(bytes, file.Invalid, root =>
            {
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out JsonElement v)
                    || !v.TryGetInt64(out long version))
                {
                    throw new IdentityException(file.Invalid);
                }

                if (version == 1)
                {
                    StrictJson json = StrictJson.Object(root, file.Invalid, "version", "name", "relayUrl");
                    return (new VerdictSettings(json.String("name"), json.StringOrNull("relayUrl")), version);
                }

                if (version is 2 or 3 or 4)
                {
                    StrictJson json = version switch
                    {
                        2 => StrictJson.Object(root, file.Invalid, "version", "name", "relayUrl", "updates"),
                        3 => StrictJson.Object(
                            root, file.Invalid, "version", "name", "relayUrl", "updates", "appearance"),
                        _ => StrictJson.Object(
                            root, file.Invalid, "version", "name", "relayUrl", "updates", "appearance", "language"),
                    };
                    StrictJson updates = StrictJson.Object(
                        json.Value("updates"), file.Invalid, "enabled", "channel", "intervalHours");
                    bool enabled = updates.Bool("enabled");
                    string? channel = updates.StringOrNull("channel");
                    long hours = updates.Long("intervalHours");
                    if (hours < UpdateSettings.MinIntervalHours || hours > UpdateSettings.MaxIntervalHours
                        || !UpdateSettings.IsValid(channel, (int)hours))
                    {
                        throw new IdentityException(file.Invalid);
                    }

                    UpdateSettings update = new(enabled, channel, (int)hours);
                    string theme = VerdictSettings.DefaultTheme;
                    if (version >= 3)
                    {
                        theme = StrictJson.Object(json.Value("appearance"), file.Invalid, "theme").String("theme");
                    }

                    string language = VerdictSettings.LanguageSystem;
                    if (version == 4)
                    {
                        language = json.String("language");
                        if (!VerdictSettings.IsLanguage(language))
                        {
                            throw new IdentityException(file.Invalid);
                        }
                    }

                    VerdictSettings loaded = new(
                        json.String("name"), json.StringOrNull("relayUrl"), update, theme, language);
                    return (loaded, version);
                }

                throw new IdentityException(file.Invalid);
            });
        }
        catch (IdentityException)
        {
            throw new IdentityException(file.Invalid);
        }
    }
}
