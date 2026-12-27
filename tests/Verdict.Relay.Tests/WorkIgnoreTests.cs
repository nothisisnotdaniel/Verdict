using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Verdict.Core.Tests;

namespace Verdict.Relay.Tests;

/// <summary>
/// Job 991: the work relay's certs/ (TLS private key) and data/ (relay.db) folders live in the checkout and are
/// ignored by the repository's .gitignore. Git itself answers, pinned to that file: no global excludes, no system
/// config and no inherited GIT_* variables.
/// </summary>
public sealed class WorkIgnoreTests
{
    private const string DocSentence =
        "- `certs/` and `data/` are ignored by git, so the TLS private key and `relay.db` are never committed from this "
        + "checkout (`.gitignore`, checked by `WorkIgnoreTests`).";

    /// <summary>The longest one git check-ignore call may run.</summary>
    private static readonly TimeSpan GitExitLimit = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData("deploy/relay/work/certs/relay.key", "deploy/relay/work/certs/")]
    [InlineData("deploy/relay/work/data/relay.db", "deploy/relay/work/data/")]
    public void SecretFilesAreIgnoredByTheRepositoryGitignore(string path, string pattern)
    {
        (int code, string output, string errors) = CheckIgnore(path);

        Assert.True(code == 0, $"git check-ignore exited with {code} for {path}: {errors}");
        Assert.Matches(
            "^\\.gitignore:[0-9]+:" + Regex.Escape(pattern) + "\\t" + Regex.Escape(path) + "\\n?$",
            output);
    }

    [Theory]
    [InlineData("deploy/relay/work/Caddyfile")]
    [InlineData("deploy/relay/work/compose.yaml")]
    public void CommittedWorkFilesAreNotIgnored(string path)
    {
        (int code, string output, string errors) = CheckIgnore(path);

        Assert.True(code == 1, $"git check-ignore exited with {code} for {path}: {errors}");
        Assert.Equal("", output);
    }

    [Fact]
    public void WorkDocSaysCertsAndDataAreIgnoredByGit()
    {
        Assert.Contains(
            DocSentence,
            Regex.Replace(RepoFiles.ReadText("docs", "relay-work.md"), "\\s+", " "),
            StringComparison.Ordinal);
    }

    private static (int Code, string Output, string Errors) CheckIgnore(string path)
    {
        ProcessStartInfo start = new("git")
        {
            WorkingDirectory = RepoFiles.Root(),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in new[] { "-c", "core.excludesFile=", "check-ignore", "--no-index", "-v", path })
        {
            start.ArgumentList.Add(argument);
        }

        string[] inherited = start.Environment.Keys
            .Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        foreach (string key in inherited)
        {
            start.Environment.Remove(key);
        }

        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";

        Process? started;
        try
        {
            started = Process.Start(start);
        }
        catch (Win32Exception)
        {
            started = null;
        }

        if (started is null)
        {
            Assert.Fail("git is needed on PATH to check the work relay's ignore rules.");
        }

        using Process process = started;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(GitExitLimit))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"git check-ignore did not exit within {GitExitLimit.TotalSeconds} s.");
        }

        process.WaitForExit();
        Assert.True(output.Wait(GitExitLimit), "git check-ignore's output did not end.");
        Assert.True(errors.Wait(GitExitLimit), "git check-ignore's error output did not end.");
        if (process.ExitCode is not 0 and not 1)
        {
            Assert.Fail($"git check-ignore exited with {process.ExitCode} (is this a git checkout?): {errors.Result}");
        }

        return (process.ExitCode, output.Result.Replace("\r\n", "\n", StringComparison.Ordinal), errors.Result);
    }
}
