using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;

namespace Verdict.Core.Tests;

/// <summary>
/// Job 684: the scripts in .github/scripts/ that release.yml runs, each started through sh or python3 with fixed input.
/// Every test has its own temp folder; git commits use fixed dates, so no clock is read.
/// </summary>
public sealed class ReleaseScriptTests : IDisposable
{
    /// <summary>The longest a script (or a git command) may run before the test fails.</summary>
    private static readonly TimeSpan ProcessExitLimit = TimeSpan.FromSeconds(10);

    private const string FixedDate = "2026-01-01T00:00:00+00:00";
    private const string Zeros = "0000000000000000000000000000000000000000";

    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("verdict-release-");

    public void Dispose()
    {
        temp.Delete(recursive: true);
    }

    // develop-version.sh (AC-3)

    [UnixFact]
    public void DevelopVersionWithoutTagsIsTheFirstPatch()
    {
        Result result = Script("develop-version.sh", ["7"], "");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("0.0.1-develop.7\n", result.Stdout);
    }

    [UnixFact]
    public void DevelopVersionIsOnePatchAboveTheHighestReleaseTag()
    {
        Result result = Script("develop-version.sh", ["7"], "v0.1.5-rc.1\nv0.2.0\nv0.1.9\n");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("0.2.1-develop.7\n", result.Stdout);
    }

    [UnixFact]
    public void DevelopVersionIgnoresDevelopTagsOddLinesAndHugeParts()
    {
        string tags = "v0.2.0\nv0.9.0-develop.3\nv1.2\nv01.2.3\nnot a tag\nv1234567890.0.0\nv0.2.0+meta\n";

        Result result = Script("develop-version.sh", ["12"], tags);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("0.2.1-develop.12\n", result.Stdout);
    }

    [UnixTheory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("07")]
    [InlineData("7a")]
    [InlineData("-7")]
    public void DevelopVersionRefusesABadRunNumber(string run)
    {
        Result result = Script("develop-version.sh", [run], "v0.2.0\n");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("", result.Stdout);
        Assert.NotEqual("", result.Stderr);
    }

    // release-version.sh (AC-4, AC-6: an existing tag is not refused here)

    [UnixTheory]
    [InlineData("release v1.2.3", "1.2.3")]
    [InlineData("release v0.1.0-rc.1", "0.1.0-rc.1")]
    [InlineData("release v10.20.30-beta.2.x-y", "10.20.30-beta.2.x-y")]
    public void ReleaseVersionPrintsTheVersionOfTheTitle(string title, string version)
    {
        Result result = Script("release-version.sh", [title], "");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(version + "\n", result.Stdout);
        Assert.Equal("", result.Stderr);
    }

    [UnixFact]
    public void ReleaseVersionDoesNotRefuseAnExistingTag()
    {
        Result result = Script("release-version.sh", ["release v1.2.3"], "v1.2.3\n");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("1.2.3\n", result.Stdout);
    }

    [UnixTheory]
    [InlineData("release v1.2.3\nrelease v1.2.4")]
    [InlineData("release v1.2.3\r")]
    [InlineData("v1.2.3")]
    [InlineData("Release v1.2.3")]
    [InlineData(" release v1.2.3")]
    [InlineData("release 1.2.3")]
    [InlineData("release v1.2")]
    [InlineData("release v01.2.3")]
    [InlineData("release v1.2.3-rc.01")]
    [InlineData("release v1.2.3+build.5")]
    [InlineData("release v1.2.3-develop.4")]
    [InlineData("release v1.2.3-rc-develop")]
    [InlineData("release v1.2.3 ")]
    public void ReleaseVersionRefusesAnyOtherTitle(string title)
    {
        Result result = Script("release-version.sh", [title], "");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("", result.Stdout);
        Assert.NotEqual("", result.Stderr);
    }

    // old-prereleases.sh (AC-5)

    [UnixFact]
    public void OldPrereleasesAreTheDevelopTagsAtOrBelowTheRelease()
    {
        string tags = string.Join(
            "\n",
            "v1.2.3-develop.5",
            "v1.2.4-develop.1",
            "v1.2.2-develop.10",
            "v1.3.0-develop.1",
            "v0.9.9-develop.2",
            "v2.0.0-develop.1",
            "v1.2.3-rc.1",
            "v1.2.3",
            "v1.2.3-develop.05",
            "v1.2.3-develop.5x",
            " v1.0.0-develop.1",
            "release notes",
            "v1.1.0-develop.7");

        Result result = Script("old-prereleases.sh", ["1.2.3"], tags);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("v1.2.3-develop.5\nv1.2.2-develop.10\nv0.9.9-develop.2\nv1.1.0-develop.7\n", result.Stdout);
    }

    [UnixFact]
    public void OldPrereleasesCompareWholeNumbersNotText()
    {
        string tags = "v10.0.0-develop.1\nv9.0.0-develop.1\nv8.10.0-develop.1\n";

        Result result = Script("old-prereleases.sh", ["9.0.0"], tags);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("v9.0.0-develop.1\nv8.10.0-develop.1\n", result.Stdout);
    }

    [UnixTheory]
    [InlineData("1.2.3-rc.1")]
    [InlineData("1.2.3-develop.4")]
    [InlineData("")]
    public void OldPrereleasesPrintNothingForAVersionWithAPart(string version)
    {
        Result result = Script("old-prereleases.sh", [version], "v1.0.0-develop.1\n");

        Assert.Equal("", result.Stdout);
        Assert.NotEqual(0, result.ExitCode);
    }

    // relay-kit.sh (job 1049, AC-6)

    [UnixTheory]
    [InlineData("1.2.3")]
    [InlineData("0.2.1-develop.7")]
    public void RelayKitHoldsExactlyTheKitFilesInOneFolder(string version)
    {
        string output = Folder("out");

        Result result = Script("relay-kit.sh", [version, output], "");

        Assert.True(result.ExitCode == 0, result.Stderr);
        string name = "verdict-relay-docker-" + version;
        string archive = Path.Combine(output, name + ".tar.gz");
        Assert.Equal([archive], Directory.GetFileSystemEntries(output));
        Dictionary<string, UnixFileMode> files = [];
        using (GZipStream unzipped = new(File.OpenRead(archive), CompressionMode.Decompress))
        using (TarReader reader = new(unzipped))
        {
            while (reader.GetNextEntry() is TarEntry entry)
            {
                Assert.Equal(0, entry.Uid);
                Assert.StartsWith(name + "/", entry.Name, StringComparison.Ordinal);
                if (entry.EntryType != TarEntryType.Directory)
                {
                    Assert.Contains(entry.EntryType, new[] { TarEntryType.RegularFile, TarEntryType.V7RegularFile });
                    files.Add(entry.Name[(name.Length + 1)..], entry.Mode);
                }
            }
        }

        const UnixFileMode Plain =
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        const UnixFileMode Program =
            Plain | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        Dictionary<string, UnixFileMode> expected = new()
        {
            [".env.example"] = Plain,
            ["README.md"] = Plain,
            ["check.sh"] = Program,
            ["compose.yaml"] = Plain,
            ["image/Dockerfile"] = Plain,
            ["tailscale/serve.json"] = Plain,
            ["updater.sh"] = Program,
        };
        Assert.Equal(expected.OrderBy(file => file.Key, StringComparer.Ordinal),
            files.OrderBy(file => file.Key, StringComparer.Ordinal));
    }

    [UnixTheory]
    [InlineData("")]
    [InlineData("v1.2.3")]
    [InlineData("1.2.3/../x")]
    [InlineData("1.2.3 x")]
    public void RelayKitRefusesABadVersion(string version)
    {
        string output = Folder("out");

        Assert.Equal(1, Script("relay-kit.sh", [version, output], "").ExitCode);

        Assert.Empty(Directory.GetFileSystemEntries(output));
    }

    [UnixFact]
    public void RelayKitNeedsTheOutputFolder()
    {
        string missing = Path.Combine(temp.FullName, "missing");

        Assert.Equal(1, Script("relay-kit.sh", ["1.2.3", missing], "").ExitCode);

        Assert.False(Directory.Exists(missing));
    }

    // vpk-files.sh (job 716, AC-11 and AC-12: the self-update files vpk wrote, moved and reported)

    [UnixFact]
    public void VpkFilesMovesEveryFileAndPrintsItsHash()
    {
        string output = Folder("vpk-out");
        string dist = Folder("dist");
        File.WriteAllText(Path.Combine(output, "VerdictDesktop-1.0.0-full.nupkg"), "a\n");
        File.WriteAllText(Path.Combine(output, "releases.osx.json"), "b\n");

        Result result = Script("vpk-files.sh", [output, dist], "");

        Assert.Equal(0, result.ExitCode);
        string[] lines = result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Contains(
            "87428fc522803d31065e7bce3cf03fe475096631e5e07bbd7a0fde60c4cf25c7  VerdictDesktop-1.0.0-full.nupkg",
            lines);
        Assert.Contains("0263829989b6fd954f72baaf2fc64bc2e2f01d692d4de72986ea808f6e99813f  releases.osx.json", lines);
        Assert.Empty(Directory.GetFileSystemEntries(output));
        Assert.True(File.Exists(Path.Combine(dist, "releases.osx.json")));
        Assert.True(File.Exists(Path.Combine(dist, "VerdictDesktop-1.0.0-full.nupkg")));
    }

    [UnixTheory]
    [InlineData("bad name.nupkg")]
    [InlineData("bad$name.json")]
    [InlineData("b\u00e4d.json")]
    public void VpkFilesRefusesANameOutsideTheSafeSetAndMovesNothing(string name)
    {
        string output = Folder("vpk-out");
        string dist = Folder("dist");
        File.WriteAllText(Path.Combine(output, "good.json"), "a\n");
        File.WriteAllText(Path.Combine(output, name), "b\n");

        Result result = Script("vpk-files.sh", [output, dist], "");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("", result.Stdout);
        Assert.Empty(Directory.GetFileSystemEntries(dist));
    }

    [UnixFact]
    public void VpkFilesRefusesAnEmptyOutputALinkAndANameAlreadyUploaded()
    {
        string dist = Folder("dist");
        Assert.Equal(1, Script("vpk-files.sh", [Folder("empty"), dist], "").ExitCode);
        Assert.Equal(1, Script("vpk-files.sh", [Path.Combine(temp.FullName, "missing"), dist], "").ExitCode);

        string linked = Folder("linked");
        File.WriteAllText(Path.Combine(temp.FullName, "target.json"), "x\n");
        File.CreateSymbolicLink(Path.Combine(linked, "releases.osx.json"), Path.Combine(temp.FullName, "target.json"));
        Assert.Equal(1, Script("vpk-files.sh", [linked, dist], "").ExitCode);

        string twice = Folder("twice");
        File.WriteAllText(Path.Combine(twice, "releases.osx.json"), "new\n");
        File.WriteAllText(Path.Combine(dist, "releases.osx.json"), "old\n");
        Result result = Script("vpk-files.sh", [twice, dist], "");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("", result.Stdout);
        Assert.Equal("old\n", File.ReadAllText(Path.Combine(dist, "releases.osx.json")));
    }

    // ci_changes.py (AC-2)

    [UnixFact]
    public void BacklogOnlyPushSkipsTheTests()
    {
        string before = CommitBase();
        Write("backlog.md", "- [ ] one\n- [ ] two\n");
        Write("backlog/002-two.md", "# Two\n");
        string after = Commit("backlog");

        Assert.Equal("tests=false\n", Changes("push", Push(before, after), after, out int exitCode));
        Assert.Equal(0, exitCode);
    }

    [UnixFact]
    public void LessonsOnlyClaudeMdEditSkipsTheTests()
    {
        string before = CommitBase();
        Write("CLAUDE.md", ClaudeMd("- one\n- two\n", "- a\n"));
        string after = Commit("lesson");

        Assert.Equal("tests=false\n", Changes("push", Push(before, after), after, out int exitCode));
        Assert.Equal(0, exitCode);
    }

    [UnixFact]
    public void LessonsPlusAnotherSectionRunsTheTests()
    {
        string before = CommitBase();
        Write("CLAUDE.md", ClaudeMd("- one\n- two\n", "- a\n- b\n"));
        string after = Commit("lesson and docs");

        Assert.Equal("tests=true\n", Changes("push", Push(before, after), after, out int exitCode));
        Assert.Equal(0, exitCode);
    }

    [UnixFact]
    public void SourceChangeRunsTheTests()
    {
        string before = CommitBase();
        Write("backlog.md", "- [ ] one\n- [ ] two\n");
        Write("src/Program.cs", "// changed\n");
        string after = Commit("source");

        Assert.Equal("tests=true\n", Changes("push", Push(before, after), after, out int exitCode));
        Assert.Equal(0, exitCode);
    }

    [UnixFact]
    public void ZeroBeforeRunsTheTests()
    {
        CommitBase();
        Write("backlog.md", "- [ ] two\n");
        string after = Commit("backlog");

        Assert.Equal("tests=true\n", Changes("push", Push(Zeros, after), after, out int exitCode));
        Assert.Equal(0, exitCode);
    }

    [UnixTheory]
    [InlineData("not-a-sha")]
    [InlineData("1111111111111111111111111111111111111111")]
    [InlineData("ABCDEF0123456789ABCDEF0123456789ABCDEF01")]
    public void BadOrUnknownBaseRunsTheTests(string before)
    {
        CommitBase();
        Write("backlog.md", "- [ ] two\n");
        string after = Commit("backlog");

        Assert.Equal("tests=true\n", Changes("push", Push(before, after), after, out int exitCode));
        Assert.Equal(0, exitCode);
    }

    [UnixFact]
    public void MissingOrUnreadablePayloadRunsTheTests()
    {
        CommitBase();
        Write("backlog.md", "- [ ] two\n");
        string after = Commit("backlog");

        Assert.Equal("tests=true\n", Changes("push", null, after, out int missingExit));
        Assert.Equal("tests=true\n", Changes("push", "{not json", after, out int brokenExit));
        Assert.Equal(0, missingExit);
        Assert.Equal(0, brokenExit);
    }

    [UnixFact]
    public void OtherEventRunsTheTests()
    {
        string before = CommitBase();
        Write("backlog.md", "- [ ] two\n");
        string after = Commit("backlog");

        Assert.Equal("tests=true\n", Changes("workflow_dispatch", Push(before, after), after, out int exitCode));
        Assert.Equal(0, exitCode);
    }

    [UnixFact]
    public void UnwritableOutputFailsTheStep()
    {
        string before = CommitBase();
        Write("backlog.md", "- [ ] two\n");
        string after = Commit("backlog");
        string events = Path.Combine(temp.FullName, "event.json");
        File.WriteAllText(events, Push(before, after));
        string folderAsOutput = Path.Combine(temp.FullName, "output-folder");
        Directory.CreateDirectory(folderAsOutput);

        Result result = Run(
            "python3",
            [RepoFiles.PathOf(".github", "scripts", "ci_changes.py")],
            "",
            Repo(),
            new Dictionary<string, string>
            {
                ["GITHUB_EVENT_NAME"] = "push",
                ["GITHUB_EVENT_PATH"] = events,
                ["GITHUB_SHA"] = after,
                ["GITHUB_OUTPUT"] = folderAsOutput,
            });

        Assert.Equal(1, result.ExitCode);
    }

    private string CommitBase()
    {
        Directory.CreateDirectory(Repo());
        Git("init", "-q");
        Write("README.md", "# Repo\n");
        Write("backlog.md", "- [ ] one\n");
        Write("backlog/001-one.md", "# One\n");
        Write("src/Program.cs", "// source\n");
        Write("CLAUDE.md", ClaudeMd("- one\n", "- a\n"));
        return Commit("base");
    }

    private static string ClaudeMd(string lessons, string docs)
    {
        return "# Conventions\n\nRules.\n\n## Lessons\n" + lessons + "\n## Docs\n" + docs;
    }

    private static string Push(string before, string after)
    {
        return "{\"before\": \"" + before + "\", \"after\": \"" + after + "\"}";
    }

    /// <summary>Runs ci_changes.py in the repo and returns what it appended to GITHUB_OUTPUT.</summary>
    private string Changes(string eventName, string? payload, string sha, out int exitCode)
    {
        string events = Path.Combine(temp.FullName, "event.json");
        if (payload is null)
        {
            File.Delete(events);
        }
        else
        {
            File.WriteAllText(events, payload);
        }

        string output = Path.Combine(temp.FullName, "github-output");
        File.WriteAllText(output, "");
        Result result = Run(
            "python3",
            [RepoFiles.PathOf(".github", "scripts", "ci_changes.py")],
            "",
            Repo(),
            new Dictionary<string, string>
            {
                ["GITHUB_EVENT_NAME"] = eventName,
                ["GITHUB_EVENT_PATH"] = events,
                ["GITHUB_SHA"] = sha,
                ["GITHUB_OUTPUT"] = output,
            });
        exitCode = result.ExitCode;
        return File.ReadAllText(output);
    }

    private string Folder(string name)
    {
        return Directory.CreateDirectory(Path.Combine(temp.FullName, name)).FullName;
    }

    private string Repo()
    {
        return Path.Combine(temp.FullName, "repo");
    }

    private void Write(string relative, string text)
    {
        string path = Path.Combine([Repo(), .. relative.Split('/')]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private string Commit(string message)
    {
        Git("add", "-A");
        Git("commit", "-q", "--no-gpg-sign", "-m", message);
        return Git("rev-parse", "HEAD").Trim();
    }

    private string Git(params string[] arguments)
    {
        Result result = Run("git", arguments, "", Repo(), new Dictionary<string, string>());
        Assert.True(result.ExitCode == 0, $"git {arguments[0]} failed: {result.Stderr}");
        return result.Stdout;
    }

    private static Result Script(string name, string[] arguments, string stdin)
    {
        string root = RepoFiles.Root();
        return Run(
            "sh",
            [Path.Combine(root, ".github", "scripts", name), .. arguments],
            stdin,
            root,
            new Dictionary<string, string>());
    }

    /// <summary>
    /// Starts the program with a clean git and GitHub environment (no GIT_* or GITHUB_* from the outer run), fixed
    /// commit dates and no global or system git config, then waits for it within <see cref="ProcessExitLimit"/>.
    /// </summary>
    private static Result Run(
        string program,
        IEnumerable<string> arguments,
        string stdin,
        string workingDirectory,
        Dictionary<string, string> environment)
    {
        ProcessStartInfo start = new(program)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (string key in start.Environment.Keys.ToArray())
        {
            if (key.StartsWith("GIT_", StringComparison.Ordinal) || key.StartsWith("GITHUB_", StringComparison.Ordinal))
            {
                start.Environment.Remove(key);
            }
        }

        start.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_AUTHOR_NAME"] = "Test";
        start.Environment["GIT_AUTHOR_EMAIL"] = "test@example.invalid";
        start.Environment["GIT_AUTHOR_DATE"] = FixedDate;
        start.Environment["GIT_COMMITTER_NAME"] = "Test";
        start.Environment["GIT_COMMITTER_EMAIL"] = "test@example.invalid";
        start.Environment["GIT_COMMITTER_DATE"] = FixedDate;
        foreach (KeyValuePair<string, string> pair in environment)
        {
            start.Environment[pair.Key] = pair.Value;
        }

        using Process process = Process.Start(start)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        try
        {
            process.StandardInput.Write(stdin);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The program exited without reading its input (release-version.sh reads none): nothing to send.
        }
        if (!process.WaitForExit(ProcessExitLimit))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"{program} did not exit within {ProcessExitLimit.TotalSeconds} s.");
        }

        process.WaitForExit();
        return new Result(process.ExitCode, stdout.Result, stderr.Result);
    }

    private sealed class Result
    {
        public Result(int exitCode, string stdout, string stderr)
        {
            ExitCode = exitCode;
            Stdout = stdout;
            Stderr = stderr;
        }

        public int ExitCode { get; }

        public string Stdout { get; }

        public string Stderr { get; }
    }
}
