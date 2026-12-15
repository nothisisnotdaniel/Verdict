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

    [Fact]
    public void OneBuildJobRunsTheFiveStepsInOrder()
    {
        string text = CiText();
        string jobs = Section(text, "jobs:");

        string[] jobNames = Lines(jobs).Where(line => Regex.IsMatch(line, @"^  [^\s#]")).ToArray();
        Assert.Equal(["  build:"], jobNames);
        Assert.Contains("\n    runs-on: ubuntu-latest\n", text, StringComparison.Ordinal);
        Assert.Contains("\n    timeout-minutes: 10\n", text, StringComparison.Ordinal);

        string[] expected =
        [
            "      - name: Check out\n        uses: actions/checkout@",
            "          persist-credentials: false\n",
            "      - name: Set up .NET\n        uses: actions/setup-dotnet@",
            "          dotnet-version: \"10.0.x\"\n",
            "      - name: Restore\n        run: dotnet restore --locked-mode --force\n",
            "      - name: Build\n        run: dotnet build --no-restore -warnaserror\n",
            "      - name: Test\n        run: dotnet test --no-build --blame-hang --blame-hang-timeout 120s\n",
        ];
        int position = 0;
        foreach (string part in expected)
        {
            int found = text.IndexOf(part, position, StringComparison.Ordinal);
            Assert.True(found >= 0, $"missing or out of order: {part}");
            position = found + part.Length;
        }

        Assert.Equal(2, UsesLine.Matches(text).Count);
        Assert.Equal(3, RunLine.Matches(text).Count);
        Assert.Equal(5, Regex.Matches(text, @"^\s*- name:", RegexOptions.Multiline).Count);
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
    public void BuildJobTurnsOffDotnetLogoAndTelemetry()
    {
        string text = CiText();

        Assert.Contains(
            "\n    env:\n      DOTNET_NOLOGO: \"1\"\n      DOTNET_CLI_TELEMETRY_OPTOUT: \"1\"\n",
            text,
            StringComparison.Ordinal);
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
