using System.Text.Json;
using Verdict.Core.Outputs;

namespace Verdict.Core.Tests.Outputs;

/// <summary>Job 811 AC-1, AC-2, AC-5, AC-6, AC-9: the quoted <c>deciders</c> and <c>consulted</c> flow lists with
/// names and short ids.</summary>
public sealed class AdrParticipantsTests
{
    private const string LongA = "q3Xa1234567890abcdefghijklmnopqrstuvwxy9fGk";
    private const string LongB = "Zz00_-abcdefghijklmnopqrstuvwxyz0123456789Y";
    private const string LongC = "Cc11abcdefghijklmnopqrstuvwxyz0123456789Ww";

    // AC-1, AC-5
    [Fact]
    public void DecidersAndConsultedAreQuotedNamesWithShortIds()
    {
        Dictionary<string, string> known = new(StringComparer.Ordinal)
        {
            [LongA] = "Ann",
            [LongC] = "  Cid\u200B ",
            ["abcdefghij"] = " \u200B\r\n ",
        };
        DecisionRecord record = Record(
            [new ParticipantId(LongA), new ParticipantId(LongB), new ParticipantId("abcdefghi"),
                new ParticipantId("abcdefghij")],
            [new ParticipantId(LongC)]);

        string[] lines = AdrDocument.Render(record, 1, null, id => known.GetValueOrDefault(id.Value)).Split('\n');

        Assert.Equal(43, LongA.Length);
        Assert.Contains("deciders: [\"Ann (q3Xa..9fGk)\", \"Zz00..789Y\", \"abcdefghi\", \"abcd..ghij\"]", lines);
        Assert.Contains("consulted: [\"Cid (Cc11..89Ww)\"]", lines);
    }

    // AC-5
    [Fact]
    public void PersonAndShortIdFollowTheFormat()
    {
        Assert.Equal("Ann (q3Xa..9fGk)", AdrDocument.Person(new ParticipantId(LongA), "Ann"));
        Assert.Equal("ann", AdrDocument.Person(new ParticipantId("ann"), null));
        Assert.Equal("ann", AdrDocument.Person(new ParticipantId("ann"), "  "));
        Assert.Equal("abcdefghi", AdrDocument.ShortId("abcdefghi"));
        Assert.Equal("abcd..ghij", AdrDocument.ShortId("abcdefghij"));
        Assert.Equal("a b", AdrDocument.ShortId("a\r\nb"));
        Assert.Equal(
            "\U0001F600\U0001F600\U0001F600\U0001F600..\U0001F601\U0001F601\U0001F601\U0001F601",
            AdrDocument.ShortId(string.Concat(Enumerable.Repeat("\U0001F600", 5)) + string.Concat(
                Enumerable.Repeat("\U0001F601", 5))));
        Assert.Equal("\U0001F600abcdefgh", AdrDocument.ShortId("\U0001F600abcdefgh"));
    }

    // AC-5: entries keep record order and are escaped with \\ and \" only.
    [Fact]
    public void EntriesEscapeBackslashAndQuoteInRecordOrder()
    {
        DecisionRecord record = Record([new ParticipantId("b\\\"o"), new ParticipantId("ann")], []);

        string[] lines = AdrDocument.Render(record, 1).Split('\n');

        Assert.Contains("deciders: [\"b\\\\\\\"o\", \"ann\"]", lines);
        Assert.DoesNotContain(lines, line => line.StartsWith("consulted:", StringComparison.Ordinal));
    }

    // AC-2
    [Fact]
    public void CraftedNamesAndIdsStayOneStringEachInTheFrontMatter()
    {
        string craftedId = "a\"\\,[{:#b";
        string craftedName = "Ann \"x\" \\ y, [a] {b}: #c\r\nz";
        string craftedConsulted = "\"\\,[\r\n{:#";
        Dictionary<string, string> known = new(StringComparer.Ordinal) { [LongA] = craftedName };
        DecisionRecord record = Record(
            [new ParticipantId(craftedId), new ParticipantId(LongA)], [new ParticipantId(craftedConsulted)]);

        string text = AdrDocument.Render(record, 1, null, id => known.GetValueOrDefault(id.Value));
        string[] lines = text.Split('\n');

        Assert.Equal(
            ["a\"\\,[{:#b", "Ann \"x\" \\ y, [a] {b}: #c z (q3Xa..9fGk)"],
            Parse(Value(lines, "deciders")));
        Assert.Equal(["\"\\,[ {:#"], Parse(Value(lines, "consulted")));
        int end = Array.IndexOf(lines, "---", 1);
        Assert.Equal(
            ["status", "date", "deciders", "consulted", "verdict-request"],
            lines[1..end].Select(line => line[..line.IndexOf(": ", StringComparison.Ordinal)]));
        Assert.DoesNotContain(text, c => char.IsControl(c) && c != '\n');
    }

    // AC-6: without a lookup every entry is the short id alone.
    [Fact]
    public void WithoutALookupEntriesAreShortIds()
    {
        DecisionRecord record = Record(
            [new ParticipantId(LongA), new ParticipantId("ann")], [new ParticipantId(LongC)]);

        string[] lines = AdrDocument.Render(record, 1).Split('\n');

        Assert.Contains("deciders: [\"q3Xa..9fGk\", \"ann\"]", lines);
        Assert.Contains("consulted: [\"Cc11..89Ww\"]", lines);
    }

    // AC-9: the other front-matter lines are as before and still read back.
    [Fact]
    public void OtherFrontMatterLinesAreUnchangedAndReadBack()
    {
        DecisionRecord record = Records.With(round: 2, supersedes: new DecisionRef("request-1", 1));

        string[] lines = AdrDocument.Render(record, 2, "0001-which-database.md", _ => "Name").Split('\n');

        Assert.Equal(
            ["---", "status: accepted", "date: 2026-12-15", "deciders: [\"Name (ann)\"]", "consulted: [\"Name (eve)\"]",
                "verdict-request: request-1", "verdict-round: 2", "supersedes: 0001-which-database.md", "---"],
            lines[..9]);
        Assert.Equal("request-1", AdrDocument.RequestIdOf(lines));
        Assert.Equal(2, AdrDocument.RoundOf(lines));
        Assert.Equal("0001-which-database.md", AdrDocument.SupersedesOf(lines));
    }

    /// <summary>The flow list read as JSON (double-quoted strings with only \\ and \" escapes are JSON too).
    /// </summary>
    private static string[] Parse(string flowList)
    {
        string[]? entries = JsonSerializer.Deserialize<string[]>(flowList);
        Assert.NotNull(entries);
        return entries;
    }

    private static string Value(string[] lines, string key)
    {
        string prefix = key + ": ";
        return Assert.Single(lines, line => line.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..];
    }

    private static DecisionRecord Record(ParticipantId[] deciders, ParticipantId[] consulted)
    {
        DecisionOption a = new("a", "A", [], []);
        DecisionOption b = new("b", "B", [], []);
        return new DecisionRecord(
            "r1", Requests.Asker, "Q", "", [a, b], null, deciders, consulted, DecisionRule.AllAgree, [], "a",
            Requests.Start);
    }
}
