using System.Runtime.Versioning;
using Bunit;
using Verdict.Core.Tests;
using Verdict.Core.Tests.Identity;
using Verdict.Core.Tests.Relay;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 716 (AC-2 to AC-8): the update loop of <see cref="VerdictApp"/> with a fake source and the fake
/// clock. Every wait is for an observable state (the last outcome, a call count, <see cref="StartupUpdate.Waits"/>:
/// the loop has set its interval timer); the clock only moves once the loop waits on it.</summary>
public sealed class UpdateTests : IDisposable
{
    private const string ReleaseBuild = "1.2.0+abc123";
    private const string DevelopBuild = "1.3.0-develop.5+abc123";
    private static readonly TimeSpan Day = TimeSpan.FromHours(24);

    private readonly FakeUpdateSources sources = new();
    private Solo? solo;

    public void Dispose()
    {
        solo?.Dispose();
    }

    // AC-2

    [Theory]
    [InlineData(0)]
    [InlineData(169)]
    [InlineData(-1)]
    public void SaveUpdateSettings_RefusesAnIntervalOutsideTheRange_ChangesNothing(int hours)
    {
        VerdictApp app = Open(ReleaseBuild);
        string file = Path.Combine(solo!.Folder, SettingsStore.FileName);
        byte[]? before = File.Exists(file) ? File.ReadAllBytes(file) : null;

        string? error = app.SaveUpdateSettings(false, UpdateChannel.Develop, hours);

        Assert.Equal("The update interval must be between 1 hour and 7 days.", error);
        Assert.Equal(VerdictApp.UpdateIntervalRefused, error);
        Assert.Equal(before, File.Exists(file) ? File.ReadAllBytes(file) : null);
        Assert.True(app.Updates.SameAs(UpdateSettings.Default));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(168)]
    public void SaveUpdateSettings_SavesAValidChoice(int hours)
    {
        VerdictApp app = Open(ReleaseBuild);

        Assert.Null(app.SaveUpdateSettings(false, UpdateChannel.Develop, hours));

        UpdateSettings saved = new SettingsStore(solo!.Folder).Load().Updates;
        Assert.Equal((false, UpdateSettings.Develop, hours), (saved.Enabled, saved.Channel, saved.IntervalHours));
        Assert.True(app.Updates.SameAs(saved));
    }

    // AC-3

    [Theory]
    [InlineData(ReleaseBuild, null, UpdateSettings.Release)]
    [InlineData(DevelopBuild, null, UpdateSettings.Develop)]
    [InlineData("1.3.0-rc.1", null, UpdateSettings.Develop)]
    [InlineData(ReleaseBuild, UpdateSettings.Develop, UpdateSettings.Develop)]
    [InlineData(DevelopBuild, UpdateSettings.Release, UpdateSettings.Release)]
    public void NewerVersion_DownloadedOnTheEffectiveChannel_ThenNoMoreChecks(
        string version, string? setting, string expectedChannel)
    {
        sources.Setup = source => source.Newer = "1.4.0";
        VerdictApp app = Open(version);
        Assert.Null(app.SaveUpdateSettings(true, UpdateChannels.FromSetting(setting), 24));
        UpdateChannel expected = UpdateChannels.FromSetting(expectedChannel)!.Value;

        app.Start();
        Waits.Until(() => app.UpdateStatus.Last is not null, "the first update outcome");

        FakeUpdateSource made = Assert.Single(sources.Made);
        Assert.Equal(expected, made.Channel);
        Assert.Equal(["IsInstalled", "CheckAsync", "DownloadAsync", "ApplyOnExit"], made.Calls);
        Assert.Equal(UpdateResultKind.Downloaded, app.UpdateStatus.Last!.Kind);
        Assert.Equal("downloaded 1.4.0, applies on restart", app.UpdateStatus.Last.Text);

        // The loop returned after the download: no timer is set and no clock move checks again.
        solo!.Clock.Advance(Day * 3);
        Assert.Equal(0, app.Updater!.Waits);
        Assert.Single(sources.Made);
        Assert.Equal(1, sources.Count("CheckAsync"));
    }

    // AC-4

    [Theory]
    [InlineData(24)]
    [InlineData(1)]
    public void NoNewerVersion_NextCheckAfterTheInterval_NotBefore(int hours)
    {
        VerdictApp app = Open(ReleaseBuild);
        Assert.Null(app.SaveUpdateSettings(true, null, hours));
        TimeSpan interval = TimeSpan.FromHours(hours);

        app.Start();
        Waits.Until(() => app.Updater!.Waits == 1, "the loop to wait for the interval");
        Assert.Equal("no newer version", app.UpdateStatus.Last!.Text);

        solo!.Clock.Advance(interval - TimeSpan.FromSeconds(1));
        Assert.Equal(1, sources.Count("CheckAsync"));
        Assert.Equal(1, app.Updater!.Waits);

        solo.Clock.Advance(TimeSpan.FromSeconds(1));
        Waits.Until(() => app.Updater!.Waits == 2, "the second check and wait");
        Assert.Equal(2, sources.Count("CheckAsync"));
        Assert.Single(sources.Made);
        Assert.Equal(0, sources.Count("DownloadAsync"));
    }

    // AC-5

    [Fact]
    public void UpdatesOff_NoSourceIsMade_UntilTurnedOn()
    {
        VerdictApp app = Open(ReleaseBuild);
        Assert.Null(app.SaveUpdateSettings(false, null, 1));

        app.Start();
        solo!.Clock.Advance(TimeSpan.FromHours(5));

        Assert.Empty(sources.Made);
        Assert.Null(app.UpdateStatus.Last);
        Assert.Equal(0, app.Updater!.Waits);

        // Turning updates on ends the wait: the loop checks at once, without a clock move.
        Assert.Null(app.SaveUpdateSettings(true, null, 1));
        Waits.Until(() => app.Updater!.Waits == 1, "the check after updates were turned on");
        Assert.Equal(1, sources.Count("CheckAsync"));
    }

    [Fact]
    public void TurnedOffWhileRunning_NoLaterChecks()
    {
        VerdictApp app = Open(ReleaseBuild);
        app.Start();
        Waits.Until(() => app.Updater!.Waits == 1, "the first check and wait");

        Assert.Null(app.SaveUpdateSettings(false, null, 24));
        solo!.Clock.Advance(Day);
        solo.Clock.Advance(Day);
        solo.Clock.Advance(Day);

        Assert.Equal(1, sources.Count("CheckAsync"));
        Assert.Equal(1, sources.Count("IsInstalled"));
        Assert.Single(sources.Made);
    }

    [Fact]
    public void NewChannelSaved_ChecksAtOnceOnIt()
    {
        VerdictApp app = Open(ReleaseBuild);
        app.Start();
        Waits.Until(() => app.Updater!.Waits == 1, "the first check and wait");

        Assert.Null(app.SaveUpdateSettings(true, UpdateChannel.Develop, 24));

        Waits.Until(() => app.Updater!.Waits == 2, "the check on the new channel");
        Assert.Equal([UpdateChannel.Release, UpdateChannel.Develop], sources.Made.Select(source => source.Channel));
        Assert.Equal(1, sources.Made[1].Count("CheckAsync"));
    }

    [Fact]
    public void SameValuesSaved_NothingSavedAndNoWake()
    {
        VerdictApp app = Open(ReleaseBuild);
        app.Start();
        Waits.Until(() => app.Updater!.Waits == 1, "the first check and wait");
        Assert.Null(app.SaveUpdateSettings(true, UpdateChannel.Release, 24));
        Waits.Until(() => app.Updater!.Waits == 2, "the check after the change");
        string file = Path.Combine(solo!.Folder, SettingsStore.FileName);
        byte[] before = File.ReadAllBytes(file);
        int changed = 0;
        app.Changed += () => Interlocked.Increment(ref changed);

        Assert.Null(app.SaveUpdateSettings(true, UpdateChannel.Release, 24));

        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.Equal(0, Volatile.Read(ref changed));
        solo.Clock.Advance(Day - TimeSpan.FromSeconds(1));
        Assert.Equal(2, sources.Count("CheckAsync"));
        Assert.Equal(2, app.Updater!.Waits);
    }

    // AC-6

    [Fact]
    public void NotInstalled_OneOutcome_NoMoreChecks()
    {
        sources.Setup = source => source.Installed = false;
        VerdictApp app = Open(ReleaseBuild);

        app.Start();
        Waits.Until(() => app.UpdateStatus.Last is not null, "the first update outcome");

        Assert.Equal("not installed", app.UpdateStatus.Last!.Text);
        Assert.Equal(["IsInstalled"], Assert.Single(sources.Made).Calls);
        solo!.Clock.Advance(Day * 3);
        Assert.Equal(1, sources.Count("IsInstalled"));
        Assert.Equal(0, app.Updater!.Waits);
    }

    // AC-7

    [Theory]
    [InlineData("IsInstalled")]
    [InlineData("CheckAsync")]
    [InlineData("DownloadAsync")]
    public void SourceThrows_FailedOutcome_NextIntervalTriesAgain(string member)
    {
        sources.Setup = source =>
        {
            source.Newer = "1.4.0";
            source.ThrowIn = member;
            source.Throw = new InvalidOperationException("Feed down");
        };
        VerdictApp app = Open(ReleaseBuild);

        app.Start();
        Waits.Until(() => app.Updater!.Waits == 1, "the failed check and wait");

        Assert.Equal("failed: InvalidOperationException: Feed down", app.UpdateStatus.Last!.Text);
        Assert.Equal(0, sources.Count("ApplyOnExit"));

        sources.Made[0].ThrowIn = null;
        solo!.Clock.Advance(Day);
        Waits.Until(() => app.UpdateStatus.Last?.Kind == UpdateResultKind.Downloaded, "the download on the retry");
        Assert.Equal(1, sources.Count("ApplyOnExit"));
    }

    [Fact]
    public void FailureMessage_OneLineCleanedCutAndWithoutUrlSecrets()
    {
        string raw = "First line\r\nsecond\tline \u0007 at https://user:pw@feed.example/a/b?token=secret#frag end";
        UpdateOutcome outcome = UpdateOutcome.Failure(Network.Start, ReleaseBuild, new HttpRequestException(raw));

        Assert.StartsWith("failed: HttpRequestException: First line", outcome.Text);
        Assert.DoesNotContain('\n', outcome.Text);
        Assert.DoesNotContain('\r', outcome.Text);
        Assert.DoesNotContain('\t', outcome.Text);
        Assert.DoesNotContain('\u0007', outcome.Text);
        Assert.Contains("https://feed.example/a/b end", outcome.Text);
        Assert.DoesNotContain("secret", outcome.Text);
        Assert.DoesNotContain("frag", outcome.Text);
        Assert.DoesNotContain("pw", outcome.Text);

        UpdateOutcome longer = UpdateOutcome.Failure(
            Network.Start, ReleaseBuild, new IOException(new string('x', 500)));
        Assert.Equal("failed: IOException: " + new string('x', 200), longer.Text);

        string huge = "https://feed.example/a?token=secret " + new string('y', 1_000_000);
        UpdateOutcome bounded = UpdateOutcome.Failure(Network.Start, ReleaseBuild, new IOException(huge));
        Assert.Equal("failed: IOException: https://feed.example/a " + new string('y', 200 - 23), bounded.Text);
    }

    [Fact]
    public void CheckNeverCompletes_StartReturns_PagesWork()
    {
        sources.Setup = source => source.Hang = true;
        VerdictApp app = Open(ReleaseBuild);

        app.Start();
        Waits.Until(() => sources.Count("CheckAsync") == 1, "the hanging check to start");

        Assert.Null(app.UpdateStatus.Last);
        using Pages pages = new();
        IRenderedComponent<SettingsPage> cut = pages.Render<SettingsPage>(app);
        Assert.Equal("No update check yet.", cut.Find("span.update-last").TextContent);
        IRenderedComponent<PeersPage> peers = pages.Render<PeersPage>(app);
        Assert.NotEmpty(peers.FindAll("textarea.paste"));
        Assert.Null(app.SaveSettings("Alice", ""));
    }

    // AC-8

    [Fact]
    public void Outcomes_AppendedToTheUpdateLog()
    {
        VerdictApp app = Open(ReleaseBuild);
        app.Start();
        Waits.Until(() => app.Updater!.Waits == 1, "the first check and wait");
        sources.Made[0].Newer = "1.4.0";
        solo!.Clock.Advance(Day);
        Waits.Until(() => app.UpdateStatus.Last?.Kind == UpdateResultKind.Downloaded, "the download");

        string[] lines = File.ReadAllLines(Path.Combine(solo.Folder, UpdateLog.FileName));

        Assert.Equal(
            [
                "2026-03-02T09:00:00Z 1.2.0 no newer version",
                "2026-03-03T09:00:00Z 1.2.0 downloaded 1.4.0, applies on restart",
            ],
            lines);
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void UpdateLog_IsOwnerOnly()
    {
        VerdictApp app = Open(ReleaseBuild);
        app.Start();
        Waits.Until(() => app.UpdateStatus.Last is not null, "the first update outcome");

        Assert.Equal(Solo.OwnerFile, File.GetUnixFileMode(Path.Combine(solo!.Folder, UpdateLog.FileName)));
    }

    [Fact]
    public void UpdateLog_KeepsTheNewest100Lines()
    {
        using TempFolder folder = new();
        UpdateLog log = new(folder.Path);

        for (int i = 0; i < 105; i++)
        {
            log.Write(new UpdateOutcome(
                Network.Start.AddHours(i), ReleaseBuild, UpdateResultKind.NoNewer, null, null));
        }

        string[] lines = File.ReadAllLines(Path.Combine(folder.Path, UpdateLog.FileName));
        Assert.Equal(100, lines.Length);
        Assert.Equal(UpdateLog.Line(new UpdateOutcome(
            Network.Start.AddHours(5), ReleaseBuild, UpdateResultKind.NoNewer, null, null)), lines[0]);
        Assert.Equal(UpdateLog.Line(new UpdateOutcome(
            Network.Start.AddHours(104), ReleaseBuild, UpdateResultKind.NoNewer, null, null)), lines[^1]);
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void LinkedUpdateLog_LeftAlone_LoopGoesOn()
    {
        VerdictApp app = Open(ReleaseBuild);
        string target = Path.Combine(solo!.Folder, "elsewhere.txt");
        File.WriteAllText(target, "kept\n");
        File.CreateSymbolicLink(Path.Combine(solo.Folder, UpdateLog.FileName), target);

        app.Start();
        Waits.Until(() => app.Updater!.Waits == 1, "the first check and wait");
        solo.Clock.Advance(Day);
        Waits.Until(() => app.Updater!.Waits == 2, "the second check and wait");

        Assert.Equal("kept\n", File.ReadAllText(target));
        Assert.NotNull(new FileInfo(Path.Combine(solo.Folder, UpdateLog.FileName)).LinkTarget);
        Assert.Equal("no newer version", app.UpdateStatus.Last!.Text);
    }

    [Fact]
    public void UpdateLogNotARegularFile_LeftAlone_LoopGoesOn()
    {
        VerdictApp app = Open(ReleaseBuild);
        string path = Path.Combine(solo!.Folder, UpdateLog.FileName);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "inside.txt"), "kept\n");

        app.Start();
        Waits.Until(() => app.Updater!.Waits == 1, "the first check and wait");
        solo.Clock.Advance(Day);
        Waits.Until(() => app.Updater!.Waits == 2, "the second check and wait");

        Assert.True(Directory.Exists(path));
        Assert.Equal(["inside.txt"], Directory.GetFileSystemEntries(path).Select(Path.GetFileName));
        Assert.Equal("no newer version", app.UpdateStatus.Last!.Text);
    }

    private VerdictApp Open(string version)
    {
        solo = new Solo(sources.Make, version);
        return solo.App;
    }
}
