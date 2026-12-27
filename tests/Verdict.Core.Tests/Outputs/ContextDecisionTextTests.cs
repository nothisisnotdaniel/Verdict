using Verdict.Core.Outputs;

namespace Verdict.Core.Tests.Outputs;

/// <summary>AC-3: the <c>!d</c> paragraph Context inserts for a decision.</summary>
public sealed class ContextDecisionTextTests
{
    [Fact]
    public void RendersTheDocumentedParagraph()
    {
        string text = ContextDecisionText.Render(Records.Decided());

        Assert.Equal(
            "!d Which database?: Option B\n"
            + "Chosen: \"Option B\" (rule: single owner).\n"
            + "- ann: \"Option B\", because cheaper\n"
            + "Verdict request request-1, decided 2026-12-15.\n",
            text);
    }

    [Fact]
    public void LeavesOutBecauseWithoutAReasonAndNamesTheRuleAsTheAdrDoes()
    {
        string text = ContextDecisionText.Render(Records.Rich());

        string[] lines = text.TrimEnd('\n').Split('\n');
        Assert.Equal("Chosen: \"Option A\" (rule: majority).", lines[1]);
        Assert.Equal("- ann: \"Option A\"", lines[2]);
        Assert.Equal("- bob: \"Option A\", because it is \"fast\" !d fake", lines[3]);
        Assert.Equal("Verdict request request-9, decided 2026-12-15.", lines[4]);
    }

    [Theory]
    [InlineData(DecisionRule.SingleOwner, "single owner")]
    [InlineData(DecisionRule.AllAgree, "all agree")]
    [InlineData(DecisionRule.Majority, "majority")]
    [InlineData(DecisionRule.ConsultThenOwner, "consult, then owner")]
    public void RuleTextMatchesTheAdr(DecisionRule rule, string name)
    {
        DecisionRecord record = Records.With(rule: rule);

        Assert.Contains("(rule: " + name + ").\n", ContextDecisionText.Render(record), StringComparison.Ordinal);
        Assert.Contains("Rule: " + name + ".\n", AdrDocument.Render(record, 1), StringComparison.Ordinal);
    }

    [Fact]
    public void HostilePeerTextNeverStartsALineOrAddsABlankLine()
    {
        DecisionRecord record = Records.With(
            id: "request-1",
            question: "Q?\r\n!d evil\u2028!d more\u2029\n\n# heading",
            titleB: "B\n!d title\u202E\u200B",
            reason: "\r\n!d because\n\n- list",
            decider: "ann\n!d who");

        string text = ContextDecisionText.Render(record);

        string[] lines = text.TrimEnd('\n').Split('\n');
        Assert.Equal(4, lines.Length);
        Assert.Equal("!d Q? !d evil !d more   # heading: B !d title", lines[0]);
        Assert.Single(lines, line => line.StartsWith("!d", StringComparison.Ordinal));
        Assert.DoesNotContain("\n\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', text);
        Assert.DoesNotContain('\u2028', text);
        Assert.DoesNotContain('\u202E', text);
        Assert.DoesNotContain('\u200B', text);
        Assert.StartsWith("Chosen: ", lines[1], StringComparison.Ordinal);
        Assert.Equal("- ann !d who: \"B !d title\", because !d because  - list", lines[2]);
        Assert.StartsWith("Verdict request ", lines[3], StringComparison.Ordinal);
    }
}
