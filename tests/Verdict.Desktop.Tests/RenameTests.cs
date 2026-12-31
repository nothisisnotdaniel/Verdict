using System.Reflection;
using System.Text.RegularExpressions;
using Verdict.Core.Tests;

namespace Verdict.Desktop.Tests;

/// <summary>Job 735: the Ask page is the Propose page. The desktop assembly names the page, its draft and its nav
/// entry Propose (AC-8), and the texts about the person who started a request say proposer (AC-6).</summary>
public sealed class RenameTests
{
    // AC-8: no AskPage, AskDraft or NavPage.Ask; ProposePage, ProposeDraft and NavPage.Propose exist.
    [Fact]
    public void DesktopAssembly_NamesThePageProposeNotAsk()
    {
        Assembly desktop = typeof(VerdictApp).Assembly;
        Assembly requests = typeof(RequestService).Assembly;
        string[] names = desktop.GetTypes().Concat(requests.GetTypes()).Select(type => type.Name).ToArray();

        Assert.DoesNotContain("AskPage", names);
        Assert.DoesNotContain("AskDraft", names);
        Assert.Contains("ProposePage", names);
        Assert.Contains("ProposeDraft", names);
        Assert.DoesNotContain("Ask", Enum.GetNames<NavPage>());
        Assert.Contains("Propose", Enum.GetNames<NavPage>());
    }

    // AC-6: the RequestService texts that name the person who started a request say proposer.
    [Fact]
    public void VerdictAppTexts_SayProposer()
    {
        Assert.Equal("Your verdict is sent; the proposer has not taken it yet.", RequestService.VerdictSent);
        Assert.Equal("Only the proposer can reopen a request.", RequestService.ReopenNotAsker);
        Assert.Equal("The proposer has too many open requests here.", RequestService.AskerFull);
    }

    // Job 757, AC-1 and AC-2: the comments of the desktop and service sources say proposer in prose; the model term
    // asker shows only in identifiers and in paramref and cref tags.
    [Fact]
    public void DesktopComments_SayProposerNotAsker()
    {
        string folder = RepoFiles.PathOf("src");
        List<string> found = [];
        HashSet<string> sayProposer = [];
        string[] paths = new[] { "Verdict.Desktop", "Verdict.Requests" }
            .SelectMany(project => Directory.EnumerateFiles(
                Path.Combine(folder, project), "*", SearchOption.AllDirectories))
            .ToArray();
        foreach (string path in paths)
        {
            string relative = Path.GetRelativePath(folder, path).Replace('\\', '/');
            bool source = relative.EndsWith(".cs", StringComparison.Ordinal)
                || relative.EndsWith(".razor", StringComparison.Ordinal);
            if (!source || IsBuildOutput(relative))
            {
                continue;
            }

            string text = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);
            foreach ((int line, string comment) in CommentsOf(text))
            {
                if (AskerWord.IsMatch(comment))
                {
                    found.Add($"{relative}:{line}: {comment.Trim()}");
                }

                if (ProposerWord.IsMatch(comment))
                {
                    sayProposer.Add(relative);
                }
            }
        }

        Assert.True(found.Count == 0, "Comments that say asker:\n" + string.Join("\n", found));
        Assert.Contains("Verdict.Desktop/VerdictApp.cs", sayProposer);
        Assert.Contains("Verdict.Requests/RequestService.cs", sayProposer);
        Assert.Contains("Verdict.Requests/Views.cs", sayProposer);
        Assert.Contains("Verdict.Desktop/RequestPage.razor", sayProposer);
    }

    private static readonly Regex AskerWord = new(@"\baskers?\b", RegexOptions.CultureInvariant);

    private static readonly Regex ProposerWord = new(@"\bproposer", RegexOptions.CultureInvariant);

    private static readonly Regex ReferenceTag = new(
        @"<(?:paramref\s+name|see\s+cref)=""[^""]*""\s*/>",
        RegexOptions.CultureInvariant);

    private static readonly Regex RazorComment = new(@"@\*.*?\*@", RegexOptions.Singleline);

    private static bool IsBuildOutput(string relative)
    {
        string[] parts = relative.Split('/');
        return parts.Contains("bin") || parts.Contains("obj");
    }

    /// <summary>The comment text per line (1-based): the rest of a line from its first <c>//</c>, and each line of
    /// a Razor <c>@* … *@</c> block, without paramref and cref tags.</summary>
    private static List<(int Line, string Comment)> CommentsOf(string text)
    {
        List<(int Line, string Comment)> comments = [];
        string[] lines = text.Split('\n');
        for (int index = 0; index < lines.Length; index++)
        {
            int start = lines[index].IndexOf("//", StringComparison.Ordinal);
            if (start >= 0)
            {
                comments.Add((index + 1, ReferenceTag.Replace(lines[index][start..], string.Empty)));
            }
        }

        foreach (Match block in RazorComment.Matches(text))
        {
            int line = text[..block.Index].Count(character => character == '\n') + 1;
            foreach (string part in block.Value.Split('\n'))
            {
                comments.Add((line, ReferenceTag.Replace(part, string.Empty)));
                line++;
            }
        }

        return comments;
    }
}
