using Verdict.Core.Outputs;

namespace Verdict.Core.Tests.Outputs;

/// <summary>AC-2 to AC-4: the MADR text, cleaning of peer text, the file name and the number.</summary>
public sealed class AdrDocumentTests
{
    [Fact]
    public void RendersFrontMatterTitleAndSectionsInOrder()
    {
        DecisionRecord record = Records.Decided();

        string text = AdrDocument.Render(record, 3);

        string expected = """
            ---
            status: accepted
            date: 2026-12-15
            deciders: ["ann"]
            consulted: ["eve"]
            verdict-request: request-1
            ---

            # Which database?

            ## Context and Problem Statement

            We need one by Q1.

            ## Considered Options

            * Option A (recommended)
            * Option B
            * Option C

            ## Decision Outcome

            Chosen option: "Option B"

            Rule: single owner.

            * ann: "Option B", because cheaper

            ## Pros and Cons of the Options

            ### Option A

            * Good, because fast
            * Bad, because costly

            ### Option B

            * Good, because cheap
            * Bad, because slow

            ### Option C

            No pros or cons were given.

            """;
        Assert.Equal(expected.ReplaceLineEndings("\n"), text);
    }

    [Fact]
    public void DateIsTheUtcDayOfDecidedAt()
    {
        DecisionOption a = new("a", "A", [], []);
        DecisionOption b = new("b", "B", [], []);
        DecisionRecord record = new(
            "r1",
            Requests.Asker,
            "Q",
            "",
            [a, b],
            null,
            [Requests.Ann],
            [],
            DecisionRule.SingleOwner,
            [],
            "a",
            new DateTimeOffset(2026, 12, 16, 1, 30, 0, TimeSpan.FromHours(5)));

        string text = AdrDocument.Render(record, 1);

        Assert.Contains("\ndate: 2026-12-15\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("consulted:", text, StringComparison.Ordinal);
    }

    [Fact]
    public void SingleLineFieldsCannotAddHeadingsListItemsOrKeys()
    {
        DecisionRecord record = Records.With(
            question: "Q\r\n# Injected\nstatus: rejected",
            titleB: "B\n## Decision Outcome",
            reason: "because\r* fake item\u2028x",
            pro: "p\n* Bad, because evil",
            con: "c\u0007\u001b[31m\rverdict-request: other",
            decider: "ann\nstatus: superseded");

        string text = AdrDocument.Render(record, 1);
        string[] lines = text.Split('\n');

        Assert.Single(lines, line => line.StartsWith("status:", StringComparison.Ordinal));
        Assert.Single(lines, line => line.StartsWith("verdict-request:", StringComparison.Ordinal));
        Assert.Single(lines, line => line.StartsWith("# ", StringComparison.Ordinal));
        Assert.Single(lines, line => line == "## Decision Outcome");
        Assert.Contains("# Q # Injected status: rejected", lines);
        Assert.Contains("deciders: [\"ann ..eded\"]", lines);
        Assert.Contains("* Good, because p * Bad, because evil", lines);
        Assert.Contains("* Bad, because c[31m verdict-request: other", lines);
        Assert.DoesNotContain(lines, line => line.StartsWith("* fake", StringComparison.Ordinal));
        Assert.DoesNotContain(text, c => char.IsControl(c) && c != '\n');
    }

    [Fact]
    public void ContextKeepsLineBreaksButLosesOtherControlCharacters()
    {
        DecisionRecord record = Records.With(context: "Line one\r\nLine\ttwo\rLine three\u0000\nLine four");

        string text = AdrDocument.Render(record, 1);

        Assert.Contains("\n\nLine one\nLinetwo\nLine three\nLine four\n\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatCharactersAreRemovedFromEveryField()
    {
        DecisionRecord record = Records.With(
            question: "Use \u202Eesab\u202C\u200B?",
            context: "a\u2066b\u2069\uFEFF\nc",
            titleB: "B\u200F",
            reason: "r\u200Dr");

        string text = AdrDocument.Render(record, 1);

        Assert.Contains("# Use esab?\n", text, StringComparison.Ordinal);
        Assert.Contains("\nab\nc\n", text, StringComparison.Ordinal);
        Assert.Contains("because rr\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain(text, c => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format);
    }

    [Theory]
    [InlineData("Which database?", "which-database")]
    [InlineData("  --Use PostgreSQL 16 (or 17)!!  ", "use-postgresql-16-or-17")]
    [InlineData("../../etc/x", "etc-x")]
    [InlineData("C:\\Windows\\system32", "c-windows-system32")]
    [InlineData("???", "decision")]
    [InlineData("", "decision")]
    [InlineData("Über Größe", "ber-gr-e")]
    public void SlugKeepsOnlyLowercaseLettersDigitsAndSingleDashes(string question, string slug)
    {
        Assert.Equal(slug, AdrDocument.Slug(question));
    }

    [Fact]
    public void SlugIsAtMost50CharactersAndEndsWithoutDash()
    {
        string question = new string('a', 49) + " bcd " + new string('e', 20);

        string slug = AdrDocument.Slug(question);

        Assert.Equal(new string('a', 49), slug);
        Assert.Equal(50, AdrDocument.Slug(new string('x', 80)).Length);
    }

    [Fact]
    public void FileNameIsTheNumberAndTheSlug()
    {
        Assert.Equal("0007-which-database.md", AdrDocument.FileName(7, "Which database?"));
        Assert.Equal("0001-etc-x.md", AdrDocument.FileName(1, "../../etc/x"));
    }

    [Fact]
    public void NextNumberIsOneMoreThanTheHighestFourDigitPrefix()
    {
        Assert.Equal(1, AdrDocument.NextNumber([]));
        Assert.Equal(1, AdrDocument.NextNumber(["README.md", "template.md", "12-short.md", "00012-long.md"]));
        Assert.Equal(13, AdrDocument.NextNumber(["0001-a.md", "0012-b.md", "0003-c.md", "0099-x.txt"]));
    }

    [Theory]
    [InlineData("request-1", true)]
    [InlineData("A.b_c:d-9", true)]
    [InlineData("", false)]
    [InlineData("has space", false)]
    [InlineData("new\nline", false)]
    [InlineData("../x/y", false)]
    [InlineData("ümlaut", false)]
    public void RequestIdMustUseTheSafeCharacters(string id, bool usable)
    {
        Assert.Equal(usable, AdrDocument.IsUsableRequestId(id));
    }

    [Fact]
    public void RequestIdLongerThan100IsNotUsable()
    {
        Assert.True(AdrDocument.IsUsableRequestId(new string('a', 100)));
        Assert.False(AdrDocument.IsUsableRequestId(new string('a', 101)));
    }

    [Fact]
    public void RequestIdIsReadOnlyFromTheFrontMatter()
    {
        string[] adr = AdrDocument.Render(Records.Decided(), 1).Split('\n');

        Assert.Equal("request-1", AdrDocument.RequestIdOf(adr));
        Assert.Null(AdrDocument.RequestIdOf(["# Title", "verdict-request: x"]));
        Assert.Null(AdrDocument.RequestIdOf(["---", "status: accepted", "---", "verdict-request: x"]));
    }
}
