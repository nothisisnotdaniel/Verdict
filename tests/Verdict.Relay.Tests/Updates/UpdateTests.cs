using System.Net;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Extensions.Logging;
using Verdict.Relay.Updates;

namespace Verdict.Relay.Tests.Updates;

/// <summary>Job 717: the relay updates itself from the GitHub releases (docs/relay.md, "Updates").</summary>
public sealed class UpdateTests
{
    private static readonly TimeSpan Day = TimeSpan.FromHours(24);

    // AC-2
    [Fact]
    public void UpdatesOffSendNothingAndLogOnce()
    {
        using UpdateRig rig = new();
        rig.Install.Version = "0.0.0-local";
        rig.Start(new Dictionary<string, string?> { ["Relay:UpdatesEnabled"] = "false" });

        for (int day = 0; day < 30; day++)
        {
            rig.Clock.Advance(Day);
        }

        Assert.Equal(0, rig.GitHub.Count);
        Assert.Equal(["Updates are off."], rig.Logs.Updates);
    }

    // AC-3
    [Fact]
    public void FirstCheckAfterFiveMinutesThenEveryInterval()
    {
        using UpdateRig rig = new();
        rig.GitHub.Serve(UpdateRig.ReleasesUrl, UpdateRig.ReleaseJson());
        rig.Start(new Dictionary<string, string?> { ["Relay:UpdateIntervalHours"] = "6" });

        rig.Clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        Assert.Equal(0, rig.GitHub.Count);

        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("Update check: no newer version than 1.2.0 on release.", rig.NextOutcome(0));
        Assert.Equal(1, rig.GitHub.Count);

        rig.Clock.Advance(TimeSpan.FromHours(6) - TimeSpan.FromSeconds(1));
        Assert.Equal(1, rig.GitHub.Count);
        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        rig.NextOutcome(1);
        Assert.Equal(2, rig.GitHub.Count);
        Assert.Equal(2, rig.Outcomes().Count);
        Assert.Equal(2, rig.Logs.Updates.Count);
    }

    // AC-4: the one request, its headers, and the version compared without +metadata.
    [Fact]
    public void CheckAsksTheReleaseListWithoutAToken()
    {
        using UpdateRig rig = new();
        rig.GitHub.Serve(UpdateRig.ReleasesUrl, UpdateRig.ReleaseJson(
            new FakeRelease("v1.2.0", false, []),
            new FakeRelease("v1.1.0", false, [])));
        rig.Start();

        Assert.Equal("Update check: no newer version than 1.2.0 on release.", rig.FirstCheck());

        SeenRequest request = Assert.Single(rig.GitHub.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(UpdateRig.ReleasesUrl, request.Url);
        Assert.Equal("verdict-relay/1.2.0", request.UserAgent);
        Assert.DoesNotContain("Authorization", request.HeaderNames, StringComparer.OrdinalIgnoreCase);
    }

    // AC-4: a develop build follows develop prereleases and ignores releases, drafts and other tags.
    [Fact]
    public void DevelopBuildChecksDevelopPrereleases()
    {
        using UpdateRig rig = new(version: "1.3.0-develop.5+abc");
        rig.GitHub.Serve(UpdateRig.ReleasesUrl, UpdateRig.ReleaseJson(
            new FakeRelease("v1.4.0", false, []),
            new FakeRelease("v1.3.0-develop.9", true, [], draft: true),
            new FakeRelease("v1.3.0-beta.9", true, []),
            new FakeRelease("v1.3.0-develop.5", true, [])));
        rig.Start();

        Assert.Equal("Update check: no newer version than 1.3.0-develop.5 on develop.", rig.FirstCheck());
    }

    // AC-4: a channel set to release takes a lower release over a develop build (a channel switch).
    [Fact]
    public void ChannelSwitchTakesALowerVersion()
    {
        using UpdateRig rig = new(version: "1.3.0-develop.5");
        rig.Publish("1.2.0");
        rig.Start(new Dictionary<string, string?> { ["Relay:UpdateChannel"] = "Release" });

        Assert.Equal("Updated from 1.3.0-develop.5 to 1.2.0, restarting.", rig.FirstCheck());
    }

    // AC-5
    [Fact]
    public void NewerReleaseReplacesTheExecutable()
    {
        AssertUpdates(RelayInstalls.RuntimeLinuxX64);
    }

    // AC-5: the zip archive and .exe names of win-x64, on any OS.
    [Fact]
    public void NewerReleaseReplacesTheWindowsExecutable()
    {
        AssertUpdates(RelayInstalls.RuntimeWinX64);
    }

    // AC-5: a develop build takes a newer develop prerelease.
    [Fact]
    public void DevelopBuildTakesNewerPrerelease()
    {
        using UpdateRig rig = new(version: "1.3.0-develop.5");
        rig.Publish("1.3.0-develop.6", prerelease: true);
        rig.Start();

        Assert.Equal("Updated from 1.3.0-develop.5 to 1.3.0-develop.6, restarting.", rig.FirstCheck());
        Assert.Equal(UpdateRig.NewBytes("1.3.0-develop.6"), File.ReadAllBytes(rig.Exe));
    }

    // AC-5: the old file mode stays (Unix).
    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void ReplacedExecutableKeepsItsMode()
    {
        using UpdateRig rig = new();
        UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute;
        File.SetUnixFileMode(rig.Exe, mode);
        rig.Publish();
        rig.Start();

        Assert.StartsWith("Updated ", rig.FirstCheck(), StringComparison.Ordinal);

        Assert.Equal(mode, File.GetUnixFileMode(rig.Exe));
    }

    public static TheoryData<string, string> Failures => new()
    {
        { "network", UpdateException.NetworkError },
        { "timeout", UpdateException.NetworkError },
        { "list500", UpdateException.NotSuccess },
        { "archive404", UpdateException.NotSuccess },
        { "listNotJson", UpdateException.UnreadableList },
        { "listObject", UpdateException.UnreadableList },
        { "noArchiveAsset", UpdateException.NoArchive },
        { "otherRuntimeOnly", UpdateException.NoArchive },
        { "noSumsAsset", UpdateException.NoSums },
        { "noSumLine", UpdateException.NoSumLine },
        { "badSumLine", UpdateException.NoSumLine },
        { "twoSumLines", UpdateException.TwoSumLines },
        { "hashMismatch", UpdateException.HashMismatch },
        { "noEntry", UpdateException.NoExecutable },
        { "entryInOtherFolder", UpdateException.NoExecutable },
        { "notAnArchive", UpdateException.UnreadableArchive },
        { "listTooLarge", UpdateException.ListTooLarge },
        { "sumsTooLarge", UpdateException.SumsTooLarge },
        { "archiveClaimsTooLarge", UpdateException.ArchiveTooLarge },
        { "redirectedToHttp", UpdateException.NotHttps },
    };

    // AC-6
    [Theory]
    [MemberData(nameof(Failures))]
    public void FailureKeepsTheRunningVersion(string failure, string reason)
    {
        using UpdateRig rig = new();
        Break(rig, failure);
        rig.Start();
        Dictionary<string, byte[]> before = UpdateRig.Snapshot(rig.ExecutableFolder);

        string outcome = rig.FirstCheck();

        AssertKept(rig, before, outcome, reason);
        AssertChecksAgain(rig);
    }

    // AC-6: an executable folder that is not writable fails before any download.
    [UnixNonRootFact]
    [UnsupportedOSPlatform("windows")]
    public void FolderThatIsNotWritableFailsBeforeAnyDownload()
    {
        using UpdateRig rig = new();
        rig.Publish();
        rig.Start();
        Dictionary<string, byte[]> before = UpdateRig.Snapshot(rig.ExecutableFolder);
        UnixFileMode mode = File.GetUnixFileMode(rig.ExecutableFolder);
        File.SetUnixFileMode(rig.ExecutableFolder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            string outcome = rig.FirstCheck();

            AssertKept(rig, before, outcome, UpdateException.NotWritable);
            Assert.Equal([UpdateRig.ReleasesUrl], rig.GitHub.Requests.Select(request => request.Url));
        }
        finally
        {
            File.SetUnixFileMode(rig.ExecutableFolder, mode);
        }
    }

    public static TheoryData<string, string> NotPossible => new()
    {
        { "development", "development build" },
        { "notSemVer", "development build" },
        { "notSingleFile", "not a single-file executable" },
        { "container", "running in a container" },
        { "runtime", "unsupported runtime" },
    };

    // AC-7
    [Theory]
    [MemberData(nameof(NotPossible))]
    public void BuildThatCannotUpdateMakesNoRequest(string kind, string reason)
    {
        using UpdateRig rig = new();
        switch (kind)
        {
            case "development":
                rig.Install.Version = "0.0.0-local+abc123";
                break;
            case "notSemVer":
                rig.Install.Version = "";
                break;
            case "notSingleFile":
                rig.Install.IsSingleFile = false;
                break;
            case "container":
                rig.Install.InContainer = true;
                break;
            default:
                rig.Install.RuntimeId = null;
                break;
        }

        rig.Publish();
        rig.Start();
        for (int day = 0; day < 30; day++)
        {
            rig.Clock.Advance(Day);
        }

        Assert.Equal(0, rig.GitHub.Count);
        Assert.Equal(["Updates are not possible for this build: " + reason + "."], rig.Logs.Updates);
        Assert.Equal(UpdateRig.OldBytes, File.ReadAllBytes(rig.Exe));
    }

    // AC-7: the relay itself under dotnet test is not a single-file release build.
    [Fact]
    public void RealInstallInTestsCannotUpdate()
    {
        RelayInstall install = new();

        Assert.StartsWith("0.0.0-local", install.Version, StringComparison.Ordinal);
        Assert.False(install.IsSingleFile);
        Assert.Equal("development build", install.CannotUpdateReason());
    }

    // AC-7: the single-file rule: the relay's own name and no verdict-relay.dll next to it.
    [Fact]
    public void SingleFileNeedsTheRelayNameAndNoDll()
    {
        using TempFolder folder = new();
        string exe = Path.Combine(folder.Path, "verdict-relay");

        Assert.True(RelayInstall.SingleFile(exe, folder.Path));
        Assert.True(RelayInstall.SingleFile(exe + ".exe", folder.Path));
        Assert.False(RelayInstall.SingleFile(Path.Combine(folder.Path, "dotnet"), folder.Path));
        File.WriteAllBytes(Path.Combine(folder.Path, "verdict-relay.dll"), [1]);
        Assert.False(RelayInstall.SingleFile(exe, folder.Path));
    }

    // AC-7
    [Theory]
    [InlineData("osx", System.Runtime.InteropServices.Architecture.Arm64, "osx-arm64")]
    [InlineData("osx", System.Runtime.InteropServices.Architecture.X64, null)]
    [InlineData("windows", System.Runtime.InteropServices.Architecture.X64, "win-x64")]
    [InlineData("windows", System.Runtime.InteropServices.Architecture.Arm64, null)]
    [InlineData("linux", System.Runtime.InteropServices.Architecture.X64, "linux-x64")]
    [InlineData("linux", System.Runtime.InteropServices.Architecture.Arm64, "linux-arm64")]
    [InlineData("linux", System.Runtime.InteropServices.Architecture.X86, null)]
    [InlineData("freebsd", System.Runtime.InteropServices.Architecture.X64, null)]
    public void RuntimeComesFromOsAndArchitecture(
        string os,
        System.Runtime.InteropServices.Architecture architecture,
        string? runtime)
    {
        System.Runtime.InteropServices.OSPlatform platform =
            System.Runtime.InteropServices.OSPlatform.Create(os.ToUpperInvariant());

        Assert.Equal(runtime, RelayInstalls.RuntimeOf(platform, architecture));
    }

    // AC-8
    [Fact]
    public async Task MessagesSurviveAnUpdate()
    {
        using UpdateRig rig = new();
        rig.Publish();
        RelayHost host = rig.Start();
        byte[] first = [1, 2, 3];
        byte[] second = [4, 5, 6];
        await Relays.PostedIdAsync(host.Client, Relays.Ann.Mailbox, first);
        await Relays.PostedIdAsync(host.Client, Relays.Ann.Mailbox, second);

        Assert.StartsWith("Updated ", rig.FirstCheck(), StringComparison.Ordinal);
        host.Restart();

        List<(string Id, DateTimeOffset ReceivedAt, byte[] Blob)> messages =
            await Relays.ListAsync(host, Relays.Ann, 1);
        Assert.Equal([first, second], messages.Select(message => message.Blob));
    }

    // AC-10
    [Fact]
    public void StartDeletesALeftoverWorkFolder()
    {
        using UpdateRig rig = new();
        Directory.CreateDirectory(Path.Combine(rig.WorkFolder, "sub"));
        File.WriteAllBytes(Path.Combine(rig.WorkFolder, "sub", "half.tar.gz"), [1, 2]);

        rig.Start(new Dictionary<string, string?> { ["Relay:UpdatesEnabled"] = "false" });

        Assert.False(Directory.Exists(rig.WorkFolder));
        Assert.Equal(UpdateRig.OldBytes, File.ReadAllBytes(rig.Exe));
    }

    // AC-10: never next to an executable that is not an updatable relay (a dotnet host, a test runner).
    [Fact]
    public void StartKeepsTheWorkFolderOfABuildThatCannotUpdate()
    {
        using UpdateRig rig = new();
        rig.Install.IsSingleFile = false;
        Directory.CreateDirectory(rig.WorkFolder);

        rig.Start();

        Assert.True(Directory.Exists(rig.WorkFolder));
    }

    [Fact]
    public void KeepsTheOldExecutableAtPreviousWhenTheUndoFailsToo()
    {
        using UpdateRig rig = new();
        rig.Publish();
        rig.Start();
        string fresh = Path.Combine(rig.WorkFolder, Path.GetFileName(rig.Exe));
        rig.FailMoves((source, target) => target == rig.Exe && (source == fresh || source == rig.Previous));

        string outcome = rig.FirstCheck();

        string expected = "Update failed: the executable cannot be replaced or put back; it is only at "
            + "verdict-relay.previous, rename it by hand; keeping 1.2.0.";
        Assert.Equal(expected, outcome);
        Assert.Equal(LogLevel.Warning, rig.Logs.Lines.Single(item => item.Message == expected).Level);
        Assert.Equal(0, rig.Restarter.Count);
        Assert.Equal(UpdateRig.OldBytes, File.ReadAllBytes(rig.Previous));
        Assert.False(File.Exists(rig.Exe));
        Assert.False(Directory.Exists(rig.WorkFolder));
        Assert.Equal(
            ["appsettings.json", Path.GetFileName(rig.Previous)],
            Directory.GetFileSystemEntries(rig.ExecutableFolder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    private static void AssertUpdates(string runtime)
    {
        using UpdateRig rig = new(runtime);
        rig.Publish();
        rig.Start();
        Wait.Until(
            () => rig.Logs.Lines.Any(line => line.Message.StartsWith("Purge removed", StringComparison.Ordinal)),
            "the start purge");
        Dictionary<string, byte[]> data = UpdateRig.Snapshot(rig.DataFolder);

        Assert.Equal("Updated from 1.2.0 to 1.3.0, restarting.", rig.FirstCheck());

        Assert.Equal(UpdateRig.NewBytes("1.3.0"), File.ReadAllBytes(rig.Exe));
        Assert.Equal(UpdateRig.OldBytes, File.ReadAllBytes(rig.Previous));
        Assert.Equal(
            UpdateRig.SettingsBytes,
            File.ReadAllBytes(Path.Combine(rig.ExecutableFolder, "appsettings.json")));
        Assert.Equal(data, UpdateRig.Snapshot(rig.DataFolder));
        Assert.False(Directory.Exists(rig.WorkFolder));
        Assert.Equal(1, rig.Restarter.Count);
        Assert.Equal(
            [
                UpdateRig.ReleasesUrl,
                UpdateRig.Download("1.3.0", "SHA256SUMS"),
                UpdateRig.Download("1.3.0", UpdateRig.ArchiveName("1.3.0", runtime)),
            ],
            rig.GitHub.Requests.Select(request => request.Url));
        Assert.All(rig.GitHub.Requests, request => Assert.Equal("verdict-relay/1.2.0", request.UserAgent));
        Assert.Equal(["Updated from 1.2.0 to 1.3.0, restarting."], rig.Logs.Updates);
    }

    private static void AssertKept(UpdateRig rig, Dictionary<string, byte[]> before, string outcome, string reason)
    {
        Assert.Equal("Update failed: " + reason + "; keeping 1.2.0.", outcome);
        Assert.DoesNotContain("://", outcome, StringComparison.Ordinal);
        LogLine line = rig.Logs.Lines.Single(item => item.Message == outcome);
        Assert.Equal(LogLevel.Warning, line.Level);
        Assert.Equal(before, UpdateRig.Snapshot(rig.ExecutableFolder));
        Assert.False(Directory.Exists(rig.WorkFolder));
        Assert.Equal(0, rig.Restarter.Count);
    }

    /// <summary>The next interval checks again (and fails or finds the same).</summary>
    private static void AssertChecksAgain(UpdateRig rig)
    {
        int requests = rig.GitHub.Count;
        rig.Clock.Advance(Day);
        rig.NextOutcome(1);
        Assert.True(rig.GitHub.Count > requests);
        Assert.Equal(0, rig.Restarter.Count);
    }

    private static void Break(UpdateRig rig, string failure)
    {
        const string Version = "1.3.0";
        string name = UpdateRig.ArchiveName(Version, rig.Runtime);
        string archiveUrl = UpdateRig.Download(Version, name);
        string sumsUrl = UpdateRig.Download(Version, "SHA256SUMS");
        string folder = "verdict-relay-" + Version + "-" + rig.Runtime;
        byte[] archive = rig.Publish(Version);
        switch (failure)
        {
            case "network":
                rig.GitHub.Fail(UpdateRig.ReleasesUrl, () => new HttpRequestException("no route to https://x/?t=1"));
                break;
            case "timeout":
                rig.GitHub.Fail(archiveUrl, () => new TaskCanceledException("timed out", new TimeoutException()));
                break;
            case "list500":
                rig.GitHub.Answer(
                    UpdateRig.ReleasesUrl,
                    () => new HttpResponseMessage(HttpStatusCode.InternalServerError)
                    {
                        Content = new StringContent("server text https://x"),
                    });
                break;
            case "archive404":
                rig.GitHub.Answer(archiveUrl, () => new HttpResponseMessage(HttpStatusCode.NotFound));
                break;
            case "listNotJson":
                rig.GitHub.Serve(UpdateRig.ReleasesUrl, Encoding.UTF8.GetBytes("<html>rate limited</html>"));
                break;
            case "listObject":
                rig.GitHub.Serve(UpdateRig.ReleasesUrl, Encoding.UTF8.GetBytes("{\"message\": \"Not Found\"}"));
                break;
            case "noArchiveAsset":
                rig.GitHub.Serve(UpdateRig.ReleasesUrl, UpdateRig.ReleaseJson(
                    new FakeRelease("v" + Version, false, ["SHA256SUMS"])));
                break;
            case "otherRuntimeOnly":
                rig.GitHub.Serve(UpdateRig.ReleasesUrl, UpdateRig.ReleaseJson(new FakeRelease(
                    "v" + Version,
                    false,
                    [UpdateRig.ArchiveName(Version, RelayInstalls.RuntimeLinuxArm64), "SHA256SUMS"])));
                break;
            case "noSumsAsset":
                rig.GitHub.Serve(UpdateRig.ReleasesUrl, UpdateRig.ReleaseJson(
                    new FakeRelease("v" + Version, false, [name])));
                break;
            case "noSumLine":
                rig.GitHub.Serve(sumsUrl, Encoding.UTF8.GetBytes(UpdateRig.Hash(archive) + "  other-" + name + "\n"));
                break;
            case "badSumLine":
                rig.GitHub.Serve(sumsUrl, Encoding.UTF8.GetBytes(UpdateRig.Hash(archive)[1..] + "  " + name + "\n"));
                break;
            case "twoSumLines":
                rig.GitHub.Serve(sumsUrl, Encoding.UTF8.GetBytes(
                    UpdateRig.Hash(archive) + "  " + name + "\n" + UpdateRig.Hash(archive) + "  " + name + "\n"));
                break;
            case "hashMismatch":
                rig.GitHub.Serve(sumsUrl, Encoding.UTF8.GetBytes(UpdateRig.Hash([9]) + "  " + name + "\n"));
                break;
            case "noEntry":
                ServeArchive(rig, Version, UpdateRig.Archive(Version, rig.Runtime, new Dictionary<string, byte[]>
                {
                    [folder + "/appsettings.json"] = [1],
                }));
                break;
            case "entryInOtherFolder":
                ServeArchive(rig, Version, UpdateRig.Archive(Version, rig.Runtime, new Dictionary<string, byte[]>
                {
                    ["verdict-relay-9.9.9-" + rig.Runtime + "/verdict-relay"] = [1],
                    ["verdict-relay"] = [2],
                }));
                break;
            case "notAnArchive":
                ServeArchive(rig, Version, Encoding.UTF8.GetBytes("not a gzip stream"));
                break;
            case "listTooLarge":
                rig.GitHub.Answer(UpdateRig.ReleasesUrl, () => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new ZeroStream(RelayUpdateService.ListMaxBytes + 1)),
                });
                break;
            case "sumsTooLarge":
                rig.GitHub.Answer(sumsUrl, () => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new ZeroStream(RelayUpdateService.SumsMaxBytes + 1)),
                });
                break;
            case "archiveClaimsTooLarge":
                rig.GitHub.Answer(archiveUrl, () => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ClaimedLengthContent(RelayUpdateService.ArchiveMaxBytes + 1),
                });
                break;
            case "redirectedToHttp":
                rig.GitHub.Answer(archiveUrl, () => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(archive),
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "http://objects.example/" + name),
                });
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(failure));
        }
    }

    private static void ServeArchive(UpdateRig rig, string version, byte[] archive)
    {
        string name = UpdateRig.ArchiveName(version, rig.Runtime);
        rig.PublishFiles(version, false, archive, Encoding.UTF8.GetBytes(UpdateRig.Hash(archive) + "  " + name + "\n"));
    }
}
