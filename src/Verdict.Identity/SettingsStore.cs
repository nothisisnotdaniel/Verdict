using System.Text.Json;
using Verdict.Core.Identity;
using Verdict.Core.Messages;

namespace Verdict.Identity;

/// <summary>The instance's own display name and relay URL.</summary>
public sealed class VerdictSettings
{
    public VerdictSettings(string name, string? relayUrl)
    {
        ArgumentNullException.ThrowIfNull(name);
        Name = name;
        RelayUrl = relayUrl;
    }

    /// <summary>The own display name ("" until the user sets one).</summary>
    public string Name { get; }

    /// <summary>The relay URL, or null until the user sets one.</summary>
    public string? RelayUrl { get; }
}

/// <summary>Keeps <see cref="VerdictSettings"/> in <c>settings.json</c> in the data folder (docs/desktop.md):
/// <c>{"version":1,"name":"…","relayUrl":"…"|null}</c>, read and written like <c>peers.json</c>
/// (<see cref="JsonFile"/>). The desktop checks the values before it saves them.</summary>
public sealed class SettingsStore
{
    public const string FileName = "settings.json";

    private const long MaxFileBytes = 64 * 1024;

    private readonly JsonFile file;

    public SettingsStore(string folder)
        : this(folder, NativeFile.EffectiveUser(), NativePlatform.Current)
    {
    }

    /// <param name="owner">The uid that must own the folder and file (tests pass another one); null on
    /// Windows.</param>
    internal SettingsStore(string folder, uint? owner, NativePlatform platform)
    {
        file = new JsonFile(folder, FileName, "The settings file", MaxFileBytes, owner, platform);
    }

    /// <summary>The saved settings, or an empty name and no relay when there is no file. Throws
    /// <see cref="IdentityException"/> for a file that is not valid or not a regular owner-only file.</summary>
    public VerdictSettings Load()
    {
        byte[]? bytes = file.ReadOrNull();
        if (bytes is null)
        {
            return new VerdictSettings("", null);
        }

        try
        {
            return StrictJson.Parse(bytes, file.Invalid, root =>
            {
                StrictJson json = StrictJson.Object(root, file.Invalid, "version", "name", "relayUrl");
                if (json.Long("version") != 1)
                {
                    throw new IdentityException(file.Invalid);
                }

                return new VerdictSettings(json.String("name"), json.StringOrNull("relayUrl"));
            });
        }
        catch (IdentityException)
        {
            throw new IdentityException(file.Invalid);
        }
    }

    public void Save(VerdictSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteString("name", settings.Name);
            StrictJson.WriteStringOrNull(writer, "relayUrl", settings.RelayUrl);
            writer.WriteEndObject();
        }

        file.Write(buffer.ToArray());
    }
}
