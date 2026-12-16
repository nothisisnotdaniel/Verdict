using Velopack;
using Velopack.Sources;

namespace Verdict.Desktop;

/// <summary>How the real source reads one channel's feed (<see cref="VelopackUpdateSource.FeedOf"/>).</summary>
internal sealed class UpdateFeed
{
    public UpdateFeed(string explicitChannel, bool prereleases, bool allowDowngrade)
    {
        ExplicitChannel = explicitChannel;
        Prereleases = prereleases;
        AllowDowngrade = allowDowngrade;
    }

    /// <summary><c>win</c> or <c>osx</c> for releases, <c>develop-win</c> or <c>develop-osx</c> for develop: the
    /// channel release.yml packs each OS's files under, so the two OSes' feeds never mix.</summary>
    public string ExplicitChannel { get; }

    /// <summary>Whether GitHub prereleases are read (develop only).</summary>
    public bool Prereleases { get; }

    /// <summary>True only when the channel differs from the running build's, so a develop build can move to the
    /// releases (a lower version) and back.</summary>
    public bool AllowDowngrade { get; }
}

/// <summary>
/// The real <see cref="IUpdateSource"/> (this project's interface): Velopack's update manager over the GitHub
/// releases of this repository (docs/update.md). The builds are unsigned, so an update is trusted only as an HTTPS
/// download from this repository's releases, which only the release workflow writes. The repository URL is fixed,
/// no access token is used (so a draft release is never seen), and a lower version is installed only after the user
/// switched the channel. Only a copy the installer put there counts as installed; the Windows portable copy and a
/// copy run from the build output never update.
/// </summary>
internal sealed class VelopackUpdateSource : IUpdateSource
{
    public const string Repository = "https://github.com/nothisisnotdaniel/Verdict";

    private readonly UpdateFeed feed;
    private UpdateManager? manager;
    private UpdateInfo? found;

    /// <param name="channel">The effective channel to check.</param>
    /// <param name="build">The channel of the running build.</param>
    public VelopackUpdateSource(UpdateChannel channel, UpdateChannel build)
    {
        feed = FeedOf(channel, build, OperatingSystem.IsWindows());
    }

    public bool IsInstalled
    {
        get
        {
            UpdateManager updates = Manager();
            return updates.IsInstalled && !updates.IsPortable;
        }
    }

    public string? FoundVersion => found?.TargetFullRelease.Version.ToString();

    /// <summary>The feed of <paramref name="channel"/> for a build of channel <paramref name="build"/> on Windows
    /// (<paramref name="windows"/>) or macOS. Pure: no network, no file.</summary>
    public static UpdateFeed FeedOf(UpdateChannel channel, UpdateChannel build, bool windows)
    {
        string os = windows ? "win" : "osx";
        bool develop = channel == UpdateChannel.Develop;
        return new UpdateFeed(develop ? "develop-" + os : os, develop, channel != build);
    }

    public async Task<bool> CheckAsync()
    {
        found = await Manager().CheckForUpdatesAsync().ConfigureAwait(false);
        return found is not null;
    }

    public async Task DownloadAsync()
    {
        if (found is null)
        {
            return;
        }

        await Manager().DownloadUpdatesAsync(found).ConfigureAwait(false);
    }

    public void ApplyOnExit()
    {
        if (found is null)
        {
            return;
        }

        // silent: no updater window; restart: false, the app is not started again.
        Manager().WaitExitThenApplyUpdates(found.TargetFullRelease, true, false);
    }

    private UpdateManager Manager()
    {
        manager ??= new UpdateManager(
            new GithubSource(Repository, null, feed.Prereleases),
            new UpdateOptions { ExplicitChannel = feed.ExplicitChannel, AllowVersionDowngrade = feed.AllowDowngrade });
        return manager;
    }
}
