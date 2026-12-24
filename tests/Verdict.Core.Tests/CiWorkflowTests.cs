using System.Text.RegularExpressions;

namespace Verdict.Core.Tests;

/// <summary>Job 682: the CI workflow, checked as plain text (no YAML package).</summary>
public sealed class CiWorkflowTests
{
    private static readonly Regex UsesLine = new(@"^\s*(-\s+)?uses:", RegexOptions.Multiline);
    private static readonly Regex RunLine = new(@"^\s*(-\s+)?run:", RegexOptions.Multiline);

    [Fact]
    public void WorkflowFolderHoldsExactlyThreeFiles()
    {
        string[] names = Directory.GetFiles(WorkflowFolder())
            .Select(path => Path.GetFileName(path))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["backlog-export.yml", "ci.yml", "release.yml"], names);
    }

    [Fact]
    public void TriggersArePushToDevelopAndMainAndEveryPullRequest()
    {
        string text = CiText();

        string triggers = Section(text, "on:");
        Assert.Equal(
            "  push:\n    branches:\n      - \"develop\"\n      - \"main\"\n  pull_request:",
            triggers);
        foreach (string forbidden in new[] { "pull_request_target", "paths", "tags", "workflow_run", "schedule" })
        {
            Assert.DoesNotContain(forbidden, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TokenIsReadOnlyAndNoShellSeesExpressionsOrSecrets()
    {
        string text = CiText();

        Assert.Equal("  contents: read", Section(text, "permissions:"));
        Assert.Single(Regex.Matches(text, @"^\s*permissions:", RegexOptions.Multiline));
        Assert.DoesNotContain(": write", text, StringComparison.Ordinal);
        Assert.DoesNotContain("write-all", text, StringComparison.Ordinal);
        foreach (string line in Lines(text).Where(line => RunLine.IsMatch(line)))
        {
            Assert.DoesNotContain("${{", line, StringComparison.Ordinal);
        }

        foreach (string forbidden in new[] { "GH_TOKEN", "GITHUB_TOKEN", "secrets." })
        {
            Assert.DoesNotContain(forbidden, text, StringComparison.Ordinal);
        }
    }

    // Job 888 AC-1: two jobs, the Linux build and the Windows one; neither waits for the other or has a condition,
    // so both run on every trigger of the workflow.
    [Fact]
    public void JobsAreTheLinuxBuildAndTheWindowsBuild()
    {
        string text = CiText();
        string jobs = Section(text, "jobs:");

        string[] jobNames = Lines(jobs).Where(line => Regex.IsMatch(line, @"^  [^\s#]")).ToArray();
        Assert.Equal(["  build:", "  build-windows:"], jobNames);
        foreach (string forbidden in new[] { "needs:", "if:", "strategy:", "matrix:", "continue-on-error" })
        {
            Assert.DoesNotContain(forbidden, jobs, StringComparison.Ordinal);
        }
    }

    // Job 682; job 888 AC-8: the Linux job's steps are unchanged.
    [Fact]
    public void BuildJobRunsTheFiveStepsInOrder()
    {
        string job = Job(CiText(), "build");

        Assert.Contains("\n    runs-on: ubuntu-latest\n", job, StringComparison.Ordinal);
        Assert.Contains("\n    timeout-minutes: 10\n", job, StringComparison.Ordinal);
        AssertSteps(
            job, "      - name: Test\n        run: dotnet test --no-build --blame-hang --blame-hang-timeout 120s\n");
    }

    // Job 888 AC-1: the Windows job builds as the Linux job does and runs only the WindowsFact tests.
    [Fact]
    public void WindowsJobRunsTheSameStepsAndOnlyTheWindowsTests()
    {
        string job = Job(CiText(), "build-windows");

        Assert.Contains("\n    runs-on: windows-latest\n", job, StringComparison.Ordinal);
        Assert.Contains("\n    timeout-minutes: 10\n", job, StringComparison.Ordinal);
        AssertSteps(
            job,
            "      - name: Test\n"
            + "        # Only the WindowsFact tests: the whole suite on Windows runs in release.yml.\n"
            + "        run: dotnet test --no-build --blame-hang --blame-hang-timeout 120s"
            + " --filter \"Category=Windows\"\n");
        Assert.Equal("Category=Windows", WindowsTraitDiscoverer.Category + "=" + WindowsTraitDiscoverer.Windows);
    }

    // Job 888 AC-1, AC-9: apart from its name, runner, comments and the test filter the Windows job is the Linux
    // job: the same env, the same actions at the same commit SHAs, the same commands.
    [Fact]
    public void WindowsJobIsTheBuildJobApartFromRunnerAndFilter()
    {
        string text = CiText();
        string linux = WithoutComments(Job(text, "build"));
        string windows = WithoutComments(Job(text, "build-windows"))
            .Replace("  build-windows:\n", "  build:\n", StringComparison.Ordinal)
            .Replace("runs-on: windows-latest", "runs-on: ubuntu-latest", StringComparison.Ordinal)
            .Replace(" --filter \"Category=Windows\"\n", "\n", StringComparison.Ordinal);

        Assert.Equal(linux, windows);
        Assert.Equal(Shas(Job(text, "build")), Shas(Job(text, "build-windows")));
        Assert.Equal(4, Shas(text).Length);
    }

    [Fact]
    public void ActionsArePinnedToCommitShas()
    {
        string text = CiText();
        Regex pinned = new(@"^\s*(-\s+)?uses: [A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+@[0-9a-f]{40} # v\d+\.\d+\.\d+$");

        string[] uses = Lines(text).Where(line => UsesLine.IsMatch(line)).ToArray();
        Assert.NotEmpty(uses);
        foreach (string line in uses)
        {
            Assert.Matches(pinned, line);
        }

        Assert.Equal(CheckoutSha(ReadWorkflow("release.yml")), CheckoutSha(text));
    }

    [Fact]
    public void BothJobsTurnOffDotnetLogoAndTelemetry()
    {
        string text = CiText();

        foreach (string name in new[] { "build", "build-windows" })
        {
            Assert.Contains(
                "\n    env:\n      DOTNET_NOLOGO: \"1\"\n      DOTNET_CLI_TELEMETRY_OPTOUT: \"1\"\n",
                Job(text, name),
                StringComparison.Ordinal);
        }
    }

    [Fact]
    public void FileStartsWithACommentBlockSayingWhatAndWhy()
    {
        string text = CiText();
        string[] comment = Lines(text).TakeWhile(line => line.StartsWith('#')).ToArray();
        string block = string.Join(" ", comment);

        Assert.True(comment.Length >= 4, "the file must start with a # comment block");
        foreach (string topic in new[] { "runs every test", "no branch or path", "read-only", "pinned" })
        {
            Assert.Contains(topic, block, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void CiDocExistsAndIsInTheDocsIndex()
    {
        Assert.True(File.Exists(Path.Combine(RepoRoot(), "docs", "ci.md")));
        string conventions = Normalize(File.ReadAllText(Path.Combine(RepoRoot(), "CLAUDE.md")));

        string docs = Section(conventions, "## Docs");
        Assert.Contains("(docs/ci.md)", docs, StringComparison.Ordinal);
        Assert.Single(Lines(conventions), line => Regex.IsMatch(line, @"\bci\.(yml|md)\b"));
    }

    // Job 888 AC-4: docs/ci.md describes the Windows job, its filter and why it runs only the WindowsFact tests.
    [Fact]
    public void CiDocDescribesTheWindowsJob()
    {
        string doc = Normalize(File.ReadAllText(Path.Combine(RepoRoot(), "docs", "ci.md")));

        foreach (string part in new[]
        {
            "`build-windows`", "`windows-latest`", "--filter \"Category=Windows\"", "`WindowsFact`", "release.yml",
        })
        {
            Assert.Contains(part, doc, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("One job", doc, StringComparison.Ordinal);
        Assert.DoesNotContain("Windows legs", doc, StringComparison.Ordinal);
    }

    private static void AssertSteps(string job, string testStep)
    {
        string[] expected =
        [
            "      - name: Check out\n        uses: actions/checkout@",
            "          persist-credentials: false\n",
            "      - name: Set up .NET\n        uses: actions/setup-dotnet@",
            "          dotnet-version: \"10.0.x\"\n",
            "      - name: Restore\n        run: dotnet restore --locked-mode --force\n",
            "      - name: Build\n        run: dotnet build --no-restore -warnaserror\n",
            testStep,
        ];
        int position = 0;
        foreach (string part in expected)
        {
            int found = job.IndexOf(part, position, StringComparison.Ordinal);
            Assert.True(found >= 0, $"missing or out of order: {part}");
            position = found + part.Length;
        }

        Assert.Equal(2, UsesLine.Matches(job).Count);
        Assert.Equal(3, RunLine.Matches(job).Count);
        Assert.Equal(5, Regex.Matches(job, @"^\s*- name:", RegexOptions.Multiline).Count);
    }

    /// <summary>The job <paramref name="name"/> under jobs:, from its "  name:" line up to the next job, ending in a
    /// newline.</summary>
    private static string Job(string text, string name)
    {
        string[] lines = Lines(text);
        int start = Array.IndexOf(lines, "  " + name + ":");
        Assert.True(start >= 0, $"no job {name}");
        string[] body = lines
            .Skip(start + 1)
            .TakeWhile(line => !Regex.IsMatch(line, @"^ {0,2}[^\s#]"))
            .ToArray();
        return string.Join("\n", new[] { lines[start] }.Concat(body)).TrimEnd('\n') + "\n";
    }

    private static string WithoutComments(string text)
    {
        return string.Join("\n", Lines(text).Where(line => !line.TrimStart().StartsWith('#')));
    }

    private static string[] Shas(string text)
    {
        return Regex.Matches(text, @"uses: [A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+@([0-9a-f]{40}) ")
            .Select(match => match.Groups[1].Value)
            .ToArray();
    }

    private static string CheckoutSha(string text)
    {
        Match match = Regex.Match(text, @"uses: actions/checkout@([0-9a-f]{40}) ");
        Assert.True(match.Success);
        return match.Groups[1].Value;
    }

    /// <summary>The lines under a top-level key (or heading) up to the next top-level line, without blank lines.</summary>
    private static string Section(string text, string header)
    {
        string[] lines = Lines(text);
        int start = Array.IndexOf(lines, header);
        Assert.True(start >= 0, $"no {header}");
        string[] body = lines
            .Skip(start + 1)
            .TakeWhile(line => line.Length == 0 || line.StartsWith(' ') || line.StartsWith("- ", StringComparison.Ordinal))
            .Where(line => line.Length > 0)
            .ToArray();
        return string.Join("\n", body);
    }

    private static string[] Lines(string text)
    {
        return text.Split('\n');
    }

    private static string CiText()
    {
        return ReadWorkflow("ci.yml");
    }

    private static string ReadWorkflow(string name)
    {
        return Normalize(File.ReadAllText(Path.Combine(WorkflowFolder(), name)));
    }

    private static string Normalize(string text)
    {
        return text.Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static string WorkflowFolder()
    {
        return Path.Combine(RepoRoot(), ".github", "workflows");
    }

    private static string RepoRoot()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Verdict.slnx")))
        {
            folder = folder.Parent;
        }

        Assert.NotNull(folder);
        return folder.FullName;
    }
}
