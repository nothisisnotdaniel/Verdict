using System.Diagnostics;
using Verdict.Core.Outputs;
using Verdict.Outputs;

namespace Verdict.Core.Tests.Outputs;

/// <summary>
/// A fresh git repository in its own temp folder (deleted on dispose), on branch main with a local user. Git reads
/// only its own empty global config (GIT_CONFIG_GLOBAL, GIT_CONFIG_NOSYSTEM), never the machine's.
/// </summary>
internal sealed class GitRepo : IDisposable
{
    /// <summary>The longest one git command of a test may run.</summary>
    private static readonly TimeSpan ProcessExitLimit = TimeSpan.FromSeconds(10);

    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("verdict-adr-");

    public GitRepo(bool init = true)
    {
        string globalConfig = System.IO.Path.Combine(temp.FullName, "gitconfig");
        File.WriteAllText(globalConfig, "");
        Environment = new Dictionary<string, string>
        {
            ["GIT_CONFIG_GLOBAL"] = globalConfig,
            ["GIT_CONFIG_NOSYSTEM"] = "1",
        };
        Path = System.IO.Path.Combine(temp.FullName, "repo");
        Directory.CreateDirectory(Path);
        if (init)
        {
            Git("init", "-q", "-b", "main");
            Git("config", "user.name", "Verdict Test");
            Git("config", "user.email", "test@verdict.invalid");
        }
    }

    public string Path { get; }

    public string Root => temp.FullName;

    public Dictionary<string, string> Environment { get; }

    public string Adr(string name)
    {
        return System.IO.Path.Combine(Path, "docs", "adr", name);
    }

    public GitAdrChannel Channel(
        string? branch = null,
        string folder = "docs/adr",
        string? repository = null,
        Func<ParticipantId, string?>? names = null)
    {
        AdrGitChannelConfig config = new("adr", repository ?? Path, folder, branch);
        return new GitAdrChannel(config, new FakeTimeProvider(Requests.Start), Environment, names);
    }

    /// <summary>Commit subjects, newest first ("" for none).</summary>
    public string[] Subjects()
    {
        (int code, string output) = TryGit("log", "--format=%s");
        return code == 0 ? output.Split('\n', StringSplitOptions.RemoveEmptyEntries) : [];
    }

    public string[] FilesOfLastCommit()
    {
        return Git("show", "--name-only", "--format=").Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    public string[] AdrFiles()
    {
        string folder = System.IO.Path.Combine(Path, "docs", "adr");
        return Directory.Exists(folder)
            ? Directory.GetFiles(folder).Select(file => System.IO.Path.GetFileName(file)).Order(StringComparer.Ordinal)
                .ToArray()
            : [];
    }

    public string Git(params string[] arguments)
    {
        (int code, string output) = TryGit(arguments);
        Assert.True(code == 0, $"git {string.Join(" ", arguments)} exited with {code}");
        return output;
    }

    public (int Code, string Output) TryGit(params string[] arguments)
    {
        ProcessStartInfo start = new("git")
        {
            WorkingDirectory = Path,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (KeyValuePair<string, string> pair in Environment)
        {
            start.Environment[pair.Key] = pair.Value;
        }

        start.Environment["GIT_CEILING_DIRECTORIES"] = temp.FullName;
        using Process process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> errors = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(ProcessExitLimit), $"git {string.Join(" ", arguments)} did not exit");
        process.WaitForExit();
        errors.Wait(ProcessExitLimit);
        Assert.True(output.Wait(ProcessExitLimit));
        return (process.ExitCode, output.Result);
    }

    public void Dispose()
    {
        temp.Delete(recursive: true);
    }
}
