using Verdict.Core.Outputs;

namespace Verdict.Outputs;

/// <summary>Builds the configured output channels.</summary>
public static class OutputChannels
{
    public static IReadOnlyList<IOutputChannel> Create(OutputConfig config, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(time);
        List<IOutputChannel> channels = [];
        foreach (OutputChannelConfig channel in config.Channels)
        {
            channels.Add(channel switch
            {
                AdrGitChannelConfig adr => new GitAdrChannel(adr, time),
                _ => throw new ArgumentException("The config holds an unknown channel type.", nameof(config)),
            });
        }

        return channels;
    }
}

/// <summary>Reads the user's output config file.</summary>
public static class OutputConfigFile
{
    /// <summary>The parsed file; a missing file gives no channels. A bad file throws
    /// <see cref="OutputConfigException"/>.</summary>
    public static OutputConfig Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            return OutputConfig.Empty;
        }

        return OutputConfig.Parse(File.ReadAllText(path));
    }
}
