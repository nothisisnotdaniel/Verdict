using Verdict.Core;
using Verdict.Core.Outputs;

namespace Verdict.Outputs;

/// <summary>Builds the configured output channels.</summary>
public static class OutputChannels
{
    /// <remarks>Webhook channels post through their own redirect-free client; no caller can hand them
    /// another. <paramref name="names"/> goes to each ADR channel (<see cref="GitAdrChannel"/>).</remarks>
    public static IReadOnlyList<IOutputChannel> Create(
        OutputConfig config,
        TimeProvider time,
        Func<ParticipantId, string?>? names = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(time);
        List<IOutputChannel> channels = [];
        foreach (OutputChannelConfig channel in config.Channels)
        {
            channels.Add(channel switch
            {
                AdrGitChannelConfig adr => new GitAdrChannel(adr, time, null, names),
                ContextChannelConfig context => new ContextDropChannel(context),
                WebhookChannelConfig webhook => new WebhookChannel(webhook, time),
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
