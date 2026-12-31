using System.Reflection;
using System.Text.RegularExpressions;
using Verdict.Core;
using Verdict.Identity;

namespace Verdict.Desktop;

/// <summary>The update feed a copy follows (docs/update.md): proper releases, or the develop prereleases.</summary>
internal enum UpdateChannel
{
    Release,
    Develop,
}

/// <summary>The running version and the channels that follow from it and from the settings.</summary>
internal static class UpdateChannels
{
    /// <summary>What <see cref="ShownVersion"/> gives for a build without a version.</summary>
    public const string DevelopmentBuild = "development build";

    // SemVer with a prerelease label (X.Y.Z-label), ASCII only; build metadata is cut off before the match.
    private static readonly Regex Prerelease = new(
        @"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*\z",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    /// <summary>The desktop assembly's informational version (<c>-p:Version</c> in a release build); empty when there
    /// is none.</summary>
    public static string CurrentVersion =>
        typeof(UpdateChannels).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion ?? "";

    /// <summary>The version without the SDK's <c>+&lt;commit&gt;</c> suffix, one line, or
    /// <see cref="DevelopmentBuild"/> when there is none.</summary>
    public static string ShownVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return DevelopmentBuild;
        }

        int plus = version.IndexOf('+', StringComparison.Ordinal);
        string core = SafeText.OneLine(plus >= 0 ? version[..plus] : version).Trim();
        return core.Length == 0 ? DevelopmentBuild : core;
    }

    /// <summary>The channel of the running build: <see cref="UpdateChannel.Develop"/> for a SemVer version with a
    /// prerelease label (such as <c>0.3.1-develop.12</c>), <see cref="UpdateChannel.Release"/> otherwise.</summary>
    public static UpdateChannel OfBuild(string? version)
    {
        if (string.IsNullOrEmpty(version))
        {
            return UpdateChannel.Release;
        }

        int plus = version.IndexOf('+', StringComparison.Ordinal);
        string core = plus >= 0 ? version[..plus] : version;
        return Prerelease.IsMatch(core) ? UpdateChannel.Develop : UpdateChannel.Release;
    }

    /// <summary>The channel the copy checks: the setting, or the build's channel when the setting is null.</summary>
    public static UpdateChannel Effective(UpdateChannel? setting, string? version)
    {
        return setting ?? OfBuild(version);
    }

    /// <summary>The setting's text (<see cref="UpdateSettings"/>) as a channel; null for null.</summary>
    public static UpdateChannel? FromSetting(string? channel)
    {
        return channel switch
        {
            UpdateSettings.Release => UpdateChannel.Release,
            UpdateSettings.Develop => UpdateChannel.Develop,
            _ => null,
        };
    }

    public static string? ToSetting(UpdateChannel? channel)
    {
        return channel switch
        {
            UpdateChannel.Release => UpdateSettings.Release,
            UpdateChannel.Develop => UpdateSettings.Develop,
            _ => null,
        };
    }

    /// <summary>The label the Settings page shows.</summary>
    public static string Label(UpdateChannel channel)
    {
        return Label(channel, Texts.English);
    }

    /// <summary>The label the Settings page shows, in the language of <paramref name="texts"/>.</summary>
    public static string Label(UpdateChannel channel, Texts texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        return texts.Get(channel == UpdateChannel.Develop ? "ChannelDevelop" : "ChannelRelease");
    }
}
