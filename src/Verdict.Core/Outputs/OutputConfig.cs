using System.Text.Json;

namespace Verdict.Core.Outputs;

/// <summary>
/// The output channels configured in the user's JSON file:
/// <c>{"channels":[{"type":"adr-git","name":..,"repository":..,"folder":..,"branch":..}]}</c>.
/// <see cref="Parse"/> refuses a bad file with <see cref="OutputConfigException"/> and a fixed text. Format:
/// docs/outputs.md.
/// </summary>
public sealed class OutputConfig
{
    public const string AdrGitType = "adr-git";
    public const string DefaultAdrFolder = "docs/adr";

    public const string InvalidJson = "The output config is not valid JSON.";
    public const string NoChannelList = "The output config needs a \"channels\" list.";
    public const string ChannelNotObject = "Every channel must be a JSON object.";
    public const string WrongValueType = "A channel setting must be a string.";
    public const string UnknownType = "A channel has an unknown type.";
    public const string BlankName = "Every channel needs a name.";
    public const string DuplicateName = "Channel names must be unique.";
    public const string RepositoryNotAbsolute = "An adr-git channel needs an absolute repository path.";
    public const string BadFolder = "The ADR folder must be a relative path without \"..\".";

    public OutputConfig(IEnumerable<OutputChannelConfig> channels)
    {
        ArgumentNullException.ThrowIfNull(channels);
        Channels = Array.AsReadOnly(channels.ToArray());
    }

    /// <summary>No channels.</summary>
    public static OutputConfig Empty { get; } = new([]);

    public IReadOnlyList<OutputChannelConfig> Channels { get; }

    public static OutputConfig Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new OutputConfigException(InvalidJson);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("channels", out JsonElement list)
                || list.ValueKind != JsonValueKind.Array)
            {
                throw new OutputConfigException(NoChannelList);
            }

            List<OutputChannelConfig> channels = [];
            HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
            foreach (JsonElement channel in list.EnumerateArray())
            {
                OutputChannelConfig parsed = ParseChannel(channel);
                if (!names.Add(parsed.Name))
                {
                    throw new OutputConfigException(DuplicateName);
                }

                channels.Add(parsed);
            }

            return new OutputConfig(channels);
        }
    }

    private static OutputChannelConfig ParseChannel(JsonElement channel)
    {
        if (channel.ValueKind != JsonValueKind.Object)
        {
            throw new OutputConfigException(ChannelNotObject);
        }

        string? type = Text(channel, "type");
        if (!string.Equals(type, AdrGitType, StringComparison.Ordinal))
        {
            throw new OutputConfigException(UnknownType);
        }

        string? name = Text(channel, "name");
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new OutputConfigException(BlankName);
        }

        string? repository = Text(channel, "repository");
        if (string.IsNullOrWhiteSpace(repository) || !Path.IsPathFullyQualified(repository))
        {
            throw new OutputConfigException(RepositoryNotAbsolute);
        }

        string? folder = Text(channel, "folder");
        if (string.IsNullOrWhiteSpace(folder))
        {
            folder = DefaultAdrFolder;
        }

        if (Path.IsPathRooted(folder)
            || folder.Split('/', '\\').Any(part => part == "..")
            || folder.Any(char.IsControl))
        {
            throw new OutputConfigException(BadFolder);
        }

        string? branch = Text(channel, "branch");
        return new AdrGitChannelConfig(
            name.Trim(),
            repository,
            folder,
            string.IsNullOrWhiteSpace(branch) ? null : branch.Trim());
    }

    /// <summary>A string setting, null when missing or JSON null; any other value kind is refused.</summary>
    private static string? Text(JsonElement channel, string key)
    {
        if (!channel.TryGetProperty(key, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new OutputConfigException(WrongValueType);
        }

        return value.GetString();
    }
}

/// <summary>One configured channel: its type and unique name.</summary>
public abstract class OutputChannelConfig
{
    protected OutputChannelConfig(string type, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Type = type;
        Name = name;
    }

    public string Type { get; }

    public string Name { get; }
}

/// <summary>An <c>adr-git</c> channel: ADRs in <see cref="Folder"/> of the git work tree at
/// <see cref="Repository"/>, committed only while HEAD is on <see cref="Branch"/> when one is set.</summary>
public sealed class AdrGitChannelConfig : OutputChannelConfig
{
    public AdrGitChannelConfig(string name, string repository, string folder, string? branch)
        : base(OutputConfig.AdrGitType, name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repository);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        Repository = repository;
        Folder = folder;
        Branch = branch;
    }

    /// <summary>The absolute path of the git work tree.</summary>
    public string Repository { get; }

    /// <summary>The ADR folder, relative to the repository (default docs/adr).</summary>
    public string Folder { get; }

    /// <summary>The branch HEAD must be on, or null for any.</summary>
    public string? Branch { get; }
}

/// <summary>A refused output config. The message is a fixed text from <see cref="OutputConfig"/>.</summary>
public sealed class OutputConfigException : Exception
{
    public OutputConfigException(string message)
        : base(message)
    {
    }
}
