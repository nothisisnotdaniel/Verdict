using System.Reflection;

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
        string[] names = desktop.GetTypes().Select(type => type.Name).ToArray();

        Assert.DoesNotContain("AskPage", names);
        Assert.DoesNotContain("AskDraft", names);
        Assert.Contains("ProposePage", names);
        Assert.Contains("ProposeDraft", names);
        Assert.DoesNotContain("Ask", Enum.GetNames<NavPage>());
        Assert.Contains("Propose", Enum.GetNames<NavPage>());
    }

    // AC-6: the VerdictApp texts that name the person who started a request say proposer.
    [Fact]
    public void VerdictAppTexts_SayProposer()
    {
        Assert.Equal("Your verdict is sent; the proposer has not taken it yet.", VerdictApp.VerdictSent);
        Assert.Equal("Only the proposer can reopen a request.", VerdictApp.ReopenNotAsker);
        Assert.Equal("The proposer has too many open requests here.", VerdictApp.AskerFull);
    }
}
