using Bunit;
using Verdict.Core;

namespace Verdict.Desktop.Tests;

/// <summary>AC-8: peer text with control characters and markup renders as placeholders and literal text, never as
/// elements; no page uses <c>MarkupString</c>.</summary>
public sealed class SafeTextTests : IDisposable
{
    private const string Name = "<b>Eve</b>\u0007";
    private readonly Network net = new();
    private readonly Pages pages = new();

    public void Dispose()
    {
        pages.Dispose();
        net.Dispose();
    }

    [Fact]
    public void Clean_ReplacesControlsKeepsNewlines()
    {
        Assert.Equal("a\nb    c��", SafeText.Clean("a\r\nb\tc\u0001\u009B"));
        Assert.Equal("a b�", SafeText.OneLine("a\nb\u001B"));
        Assert.Equal("", SafeText.Clean(null));
    }

    [Theory]
    [InlineData('\u200B')]
    [InlineData('\u200E')]
    [InlineData('\u200F')]
    [InlineData('\u202A')]
    [InlineData('\u202E')]
    [InlineData('\u2060')]
    [InlineData('\u2066')]
    [InlineData('\u2069')]
    [InlineData('\uFEFF')]
    public void Clean_ReplacesBidiAndInvisibleSpacers(char hidden)
    {
        Assert.Equal("Ali\uFFFDce", SafeText.OneLine("Ali" + hidden + "ce"));
    }

    [Fact]
    public void Clean_KeepsJoiners()
    {
        Assert.Equal("a\u200Cb\u200Dc", SafeText.Clean("a\u200Cb\u200Dc"));
    }

    [Fact]
    public async Task PeerText_RendersLiterally()
    {
        VerdictApp eve = net.Open("Eve", 5);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(eve.SaveSettings(Name, net.RelayUrl.AbsoluteUri));
        Network.Introduce(eve, bob);
        ProposeDraft draft = new()
        {
            Question = "<script>alert(1)</script>\u0001",
            Context = "<b>bold</b>\u0002\nnext",
        };
        draft.Options[0].Title = "<i>One</i>\u0003";
        draft.Options[0].Pros = "<u>pro</u>\u0004";
        draft.Options[1].Title = "Two";
        draft.Deciders.Add(bob.OwnId);
        Assert.Null(eve.Send(draft).Error);
        await Network.PollAsync(eve, bob);
        string key = Assert.Single(bob.Inbox).Key;
        Assert.Null(eve.Comment(key, "<img src=x>\u0005"));
        await Network.PollAsync(eve, bob);

        IRenderedComponent<RequestPage> cut = pages.Render<RequestPage>(bob, p => p.Add(x => x.Key, key));
        IRenderedComponent<RequestList> inbox = pages.Render<RequestList>(bob, p => p.Add(x => x.Mine, false));
        IRenderedComponent<PeersPage> peers = pages.Render<PeersPage>(bob);

        Assert.Equal("<script>alert(1)</script>�", cut.Find("h1.question").TextContent);
        Assert.Equal("<b>bold</b>�\nnext", cut.Find("div.context").TextContent);
        Assert.Equal("Proposed by <b>Eve</b>�", cut.Find("span.asker").TextContent);
        Assert.StartsWith("<i>One</i>�", cut.Find(".option h2").TextContent, StringComparison.Ordinal);
        Assert.Equal("<u>pro</u>�", cut.Find(".option li.pro .text").TextContent);
        Assert.Equal("<img src=x>�", cut.Find(".comment .text").TextContent);
        Assert.Equal("<b>Eve</b>�", cut.Find(".comment .author").TextContent);
        Assert.Equal("<b>Eve</b>�", peers.Find("li.peer .name").TextContent);
        Assert.Equal("<script>alert(1)</script>�", inbox.Find("button.open").TextContent);
        foreach (string tag in new[] { "script", "b", "i", "u", "img" })
        {
            Assert.Empty(cut.FindAll(tag));
            Assert.Empty(inbox.FindAll(tag));
            Assert.Empty(peers.FindAll(tag));
        }

        Assert.DoesNotContain('\u0001', cut.Markup);
        Assert.DoesNotContain('\u0007', peers.Markup);
    }

    [Fact]
    public void Sources_UseNoMarkupString()
    {
        string[] files = new[] { "Verdict.Desktop", "Verdict.DecisionUi", "Verdict.Requests", "Verdict.Core" }
            .SelectMany(project => Directory.GetFiles(
                Path.Combine(RepoRoot(), "src", project), "*.*", SearchOption.AllDirectories))
            .Where(file => file.EndsWith(".razor", StringComparison.Ordinal) || file.EndsWith(".cs", StringComparison.Ordinal))
            .Where(file => !file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .ToArray();

        Assert.NotEmpty(files);
        Assert.Contains(files, file => Path.GetFileName(file) == "SafeText.cs");
        Assert.All(files, file => Assert.DoesNotContain("MarkupString", File.ReadAllText(file), StringComparison.Ordinal));
    }

    private static string RepoRoot()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Verdict.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }
}
