using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Verdict.Outputs;

/// <summary>The end of one git command: its exit code and stdout, or a fixed error when it did not run to the
/// end.</summary>
internal sealed class GitResult
{
    public GitResult(int exitCode, string output, string? error)
    {
        ExitCode = exitCode;
        Output = output;
        Error = error;
    }

    public int ExitCode { get; }

    public string Output { get; }

    /// <summary>A fixed text when git could not start or took too long; null when it ran to the end.</summary>
    public string? Error { get; }
}

/// <summary>
/// Runs git in one work tree without a shell (arguments through <see cref="ProcessStartInfo.ArgumentList"/>), with
/// no terminal prompt, literal pathspecs and no search above the work tree. Its stderr is read and dropped, so no
/// git text reaches an error.
/// </summary>
internal sealed class GitRunner
{
    public const string CommandFailed = "A git command failed.";
    public const string NotStarted = "Git could not be started.";
    public const string TookTooLong = "A git command took too long.";

    /// <summary>The longest one git command may run (hooks included).</summary>
    public static readonly TimeSpan CommandLimit = TimeSpan.FromMinutes(2);

    /// <summary>Variables from the caller's environment that would point git at another repository.</summary>
    private static readonly string[] Cleared =
    [
        "GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_OBJECT_DIRECTORY", "GIT_ALTERNATE_OBJECT_DIRECTORIES",
        "GIT_NAMESPACE", "GIT_COMMON_DIR", "GIT_PREFIX",
    ];

    private readonly string workTree;
    private readonly TimeProvider time;
    private readonly IReadOnlyDictionary<string, string>? environment;

    public GitRunner(string workTree, TimeProvider time, IReadOnlyDictionary<string, string>? environment)
    {
        this.workTree = workTree;
        this.time = time;
        this.environment = environment;
    }

    /// <summary>Runs <c>git</c> with the arguments; writes <paramref name="input"/> to stdin when given. With
    /// <paramref name="date"/>, it is the author and committer date.</summary>
    public async Task<GitResult> RunAsync(
        IReadOnlyList<string> arguments,
        string? input,
        CancellationToken cancel,
        DateTimeOffset? date = null)
    {
        ProcessStartInfo start = new("git")
        {
            WorkingDirectory = workTree,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (string name in Cleared)
        {
            start.Environment.Remove(name);
        }

        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_LITERAL_PATHSPECS"] = "1";
        string? parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(workTree));
        if (parent is not null)
        {
            start.Environment["GIT_CEILING_DIRECTORIES"] = parent;
        }

        if (date is { } when)
        {
            string raw = when.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) + " +0000";
            start.Environment["GIT_AUTHOR_DATE"] = raw;
            start.Environment["GIT_COMMITTER_DATE"] = raw;
        }

        if (environment is not null)
        {
            foreach (KeyValuePair<string, string> pair in environment)
            {
                start.Environment[pair.Key] = pair.Value;
            }
        }

        using Process process = new() { StartInfo = start };
        try
        {
            if (!process.Start())
            {
                return new GitResult(-1, "", NotStarted);
            }
        }
        catch (Win32Exception)
        {
            return new GitResult(-1, "", NotStarted);
        }

        using CancellationTokenSource limit = new(CommandLimit, time);
        using CancellationTokenSource both = CancellationTokenSource.CreateLinkedTokenSource(cancel, limit.Token);
        try
        {
            Task<string> output = process.StandardOutput.ReadToEndAsync(both.Token);
            Task<string> errors = process.StandardError.ReadToEndAsync(both.Token);
            try
            {
                if (input is not null)
                {
                    await process.StandardInput.WriteAsync(input.AsMemory(), both.Token);
                }

                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // git ended before it read stdin; its exit code tells what happened.
            }

            await process.WaitForExitAsync(both.Token);
            string text = await output;
            await errors;
            return new GitResult(process.ExitCode, text, null);
        }
        catch (OperationCanceledException)
        {
            Stop(process);
            cancel.ThrowIfCancellationRequested();
            return new GitResult(-1, "", TookTooLong);
        }
    }

    private static void Stop(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Already ended.
        }
        catch (Win32Exception)
        {
            // Could not be stopped; it ends on its own.
        }
    }
}
