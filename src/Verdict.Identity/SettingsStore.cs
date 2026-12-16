using System.Text.Json;
using Verdict.Core.Identity;
using Verdict.Core.Messages;

namespace Verdict.Identity;

/// <summary>The instance's own display name, relay URL and update settings.</summary>
public sealed class VerdictSettings
{
    public VerdictSettings(string name, string? relayUrl)
        : this(name, relayUrl, UpdateSettings.Default)
    {
    }

    public VerdictSettings(string name, string? relayUrl, UpdateSettings updates)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(updates);
        Name = name;
        RelayUrl = relayUrl;
        Updates = updates;
    }

    /// <summary>The own display name ("" until the user sets one).</summary>
    public string Name { get; }

    /// <summary>The relay URL, or null until the user sets one.</summary>
    public string? RelayUrl { get; }

    /// <summary>Whether, from which channel and how often the desktop app updates itself (docs/update.md).</summary>
    public UpdateSettings Updates { get; }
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
/// <c>{"version":2,"name":"…","relayUrl":"…"|null,"updates":{"enabled":true,"channel":"release"|"develop"|null,
/// "intervalHours":24}}</c>, read and written like <c>peers.json</c> (<see cref="JsonFile"/>). A version 1 file
/// (no <c>updates</c>) loads with <see cref="UpdateSettings.Default"/>; the first save over it keeps it as
/// <c>settings.v1.json</c> (owner-only, never over an existing one). The desktop checks the values before it saves
/// them.</summary>
public sealed class SettingsStore
{
    public const string FileName = "settings.json";

    /// <summary>The copy of a version 1 file, kept by the first save that writes version 2.</summary>
    public const string Version1FileName = "settings.v1.json";

    private const long MaxFileBytes = 64 * 1024;

    private readonly JsonFile file;
    private readonly string version1Path;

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
    }

    /// <summary>The saved settings, or an empty name, no relay and the update defaults when there is no file. Throws
    /// <see cref="IdentityException"/> for a file that is not valid or not a regular owner-only file.</summary>
    public VerdictSettings Load()
    {
        byte[]? bytes = file.ReadOrNull();
        if (bytes is null)
        {
            return new VerdictSettings("", null);
        }

        return Parse(bytes).Settings;
    }

    /// <summary>Writes version 2. When the file there is a valid version 1 file and no <c>settings.v1.json</c>
    /// exists, the old file is first copied there owner-only; a failed copy fails the save.</summary>
    public void Save(VerdictSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 2);
            writer.WriteString("name", settings.Name);
            StrictJson.WriteStringOrNull(writer, "relayUrl", settings.RelayUrl);
            writer.WriteStartObject("updates");
            writer.WriteBoolean("enabled", settings.Updates.Enabled);
            StrictJson.WriteStringOrNull(writer, "channel", settings.Updates.Channel);
            writer.WriteNumber("intervalHours", settings.Updates.IntervalHours);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        KeepVersion1();
        file.Write(buffer.ToArray());
    }

    private void KeepVersion1()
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
            // A file that cannot be read or is not valid is replaced as before: there is no version 1 file to keep.
            return;
        }

        if (version != 1 || OwnerOnlyFile.Exists(version1Path))
        {
            return;
        }

        KeyStore.CreateOwnerOnly(version1Path, old);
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

                if (version == 2)
                {
                    StrictJson json = StrictJson.Object(root, file.Invalid, "version", "name", "relayUrl", "updates");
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
                    return (new VerdictSettings(json.String("name"), json.StringOrNull("relayUrl"), update), version);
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
