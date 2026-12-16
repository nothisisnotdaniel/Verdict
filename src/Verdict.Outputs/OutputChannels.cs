using Verdict.Core.Outputs;

namespace Verdict.Outputs;

/// <summary>Builds the configured output channels.</summary>
public static class OutputChannels
{
    /// <param name="http">The client webhook channels post with; it should not follow redirects
    /// (<see cref="WebhookChannel.CreateHttpClient"/>).</param>
    public static IReadOnlyList<IOutputChannel> Create(OutputConfig config, TimeProvider time, HttpClient http)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(http);
        List<IOutputChannel> channels = [];
        foreach (OutputChannelConfig channel in config.Channels)
        {
            channels.Add(channel switch
            {
                AdrGitChannelConfig adr => new GitAdrChannel(adr, time),
                ContextChannelConfig context => new ContextDropChannel(context),
                WebhookChannelConfig webhook => new WebhookChannel(webhook, time, http),
                _ => throw new ArgumentException("The config holds an unknown channel type.", nameof(config)),
            });
        }

        return channels;
    }
}

/// <summary>Reads the user's output config file.</summary>
public static class OutputConfigFile
{
    public const string TooLarge = "The output config file is larger than 1 MB.";

    /// <summary>The largest config file read.</summary>
    public const long MaxBytes = 1024 * 1024;

    /// <summary>The parsed file; a missing file gives no channels. A bad file throws
    /// <see cref="OutputConfigException"/>.</summary>
    public static OutputConfig Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            return OutputConfig.Empty;
        }

        if (new FileInfo(path).Length > MaxBytes)
        {
            throw new OutputConfigException(TooLarge);
        }

        return OutputConfig.Parse(File.ReadAllText(path));
    }
}
