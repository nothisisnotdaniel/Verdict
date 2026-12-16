using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Verdict.Core.Outputs;

namespace Verdict.Core.Tests.Outputs;

/// <summary>AC-2: the version-1 decision JSON, its round trip and its refusals.</summary>
public sealed class DecisionJsonTests
{
    [Fact]
    public void WritesTheDocumentedShape()
    {
        DecisionRecord record = Records.With(source: new ContextSource("Projects/Queue.md", "q-12"));

        string json = Encoding.UTF8.GetString(DecisionJson.Write(record));

        string expected = """
            {"version":1,"id":"request-1","asker":"asker","question":"Which database?","context":"We need one by Q1.",
            "options":[{"id":"a","title":"Option A","pros":["fast"],"cons":["costly"]},
            {"id":"b","title":"Option B","pros":["cheap"],"cons":["slow"]}],
            "recommendation":"a","deciders":["ann"],"consulted":["eve"],"rule":"single-owner",
            "verdicts":[{"decider":"ann","option":"b","at":"2026-12-15T09:00:00Z","reason":"cheaper"}],
            "decidedOption":"b","decidedAt":"2026-12-15T09:00:00Z",
            "contextSource":{"note":"Projects/Queue.md","question":"q-12"},"round":1,"supersedes":null}
            """.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal);
        Assert.Equal(expected, json);
    }

    [Fact]
    public void WritesUtf8WithoutBomAndNullsForMissingValues()
    {
        DecisionRecord rich = Records.Rich();

        byte[] bytes = DecisionJson.Write(rich);
        JsonNode root = JsonNode.Parse(bytes)!;

        Assert.NotEqual(0xEF, bytes[0]);
        Assert.Null(root["recommendation"]);
        Assert.Null(root["verdicts"]![0]!["reason"]);
        Assert.Equal("majority", (string?)root["rule"]);
        Assert.Equal("2026-12-15T09:30:00.1234567Z", (string?)root["decidedAt"]);
        Assert.Equal("2026-12-15T09:01:00Z", (string?)root["verdicts"]![0]!["at"]);
        Assert.Equal("Which queue?\u2028Really?", (string?)root["question"]);
        Assert.Equal("Option \"B\" <b>&amp;</b>", (string?)root["options"]![1]!["title"]);
        JsonNode plain = JsonNode.Parse(DecisionJson.Write(Records.Decided()))!;
        Assert.Equal(JsonValueKind.Null, plain["contextSource"]?.GetValueKind() ?? JsonValueKind.Null);
        Assert.True(plain.AsObject().ContainsKey("contextSource"));
    }

    [Theory]
    [InlineData(DecisionRule.SingleOwner, "single-owner")]
    [InlineData(DecisionRule.AllAgree, "all-agree")]
    [InlineData(DecisionRule.Majority, "majority")]
    [InlineData(DecisionRule.ConsultThenOwner, "consult-then-owner")]
    public void NamesEveryRule(DecisionRule rule, string name)
    {
        DecisionRecord record = Records.With(rule: rule);

        JsonNode root = JsonNode.Parse(DecisionJson.Write(record))!;

        Assert.Equal(name, (string?)root["rule"]);
        Assert.Equal(rule, DecisionJson.Read(DecisionJson.Write(record)).Rule);
    }

    [Fact]
    public void ReadOfWriteGivesTheSameRecord()
    {
        foreach (DecisionRecord record in new[] { Records.Decided(), Records.Rich(), HostileRecord() })
        {
            DecisionRecord back = DecisionJson.Read(DecisionJson.Write(record));

            AssertSame(record, back);
        }
    }

    public static TheoryData<string, string> Refused()
    {
        string valid = Encoding.UTF8.GetString(DecisionJson.Write(Records.Rich()));
        return new TheoryData<string, string>
        {
            { "{not json", DecisionJson.InvalidJson },
            { "", DecisionJson.InvalidJson },
            { "[]", DecisionJson.BadField },
            { Change(valid, root => root["version"] = 2), DecisionJson.WrongVersion },
            { Change(valid, root => root["version"] = "1"), DecisionJson.BadField },
            { Change(valid, root => root.Remove("version")), DecisionJson.BadField },
            { Change(valid, root => root.Remove("question")), DecisionJson.BadField },
            { Change(valid, root => root["question"] = 5), DecisionJson.BadField },
            { Change(valid, root => root.Remove("recommendation")), DecisionJson.BadField },
            { Change(valid, root => root.Remove("contextSource")), DecisionJson.BadField },
            { Change(valid, root => root["contextSource"] = "note"), DecisionJson.BadField },
            { Change(valid, root => root["contextSource"]!.AsObject().Remove("question")), DecisionJson.BadField },
            { Change(valid, root => root["options"] = new JsonObject()), DecisionJson.BadField },
            { Change(valid, root => root["options"]![0]!.AsObject().Remove("pros")), DecisionJson.BadField },
            { Change(valid, root => root["options"]![0]!["pros"] = new JsonArray(1)), DecisionJson.BadField },
            { Change(valid, root => root["verdicts"]![0] = "ann"), DecisionJson.BadField },
            { Change(valid, root => root["verdicts"]![0]!["reason"] = 3), DecisionJson.BadField },
            { Change(valid, root => root["rule"] = "dictator"), DecisionJson.BadField },
            { Change(valid, root => root["decidedAt"] = "2026-12-15T09:00:00+01:00"), DecisionJson.BadField },
            { Change(valid, root => root["decidedAt"] = "yesterday"), DecisionJson.BadField },
            { Change(valid, root => root["decidedOption"] = "z"), DecisionJson.BadRecord },
            { Change(valid, root => root["id"] = " "), DecisionJson.BadRecord },
            { Change(valid, root => root["contextSource"]!["question"] = "a b"), DecisionJson.BadRecord },
        };
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public void RefusesBadInputWithAFixedText(string json, string message)
    {
        DecisionJsonException error = Assert.Throws<DecisionJsonException>(
            () => DecisionJson.Read(Encoding.UTF8.GetBytes(json)));

        Assert.Equal(message, error.Message);
    }

    [Fact]
    public void RefusesInputOverOneMegabyte()
    {
        byte[] valid = DecisionJson.Write(Records.Decided());
        byte[] large = new byte[DecisionJson.MaxBytes + 1];
        valid.CopyTo(large, 0);
        large.AsSpan(valid.Length).Fill((byte)' ');

        DecisionJsonException error = Assert.Throws<DecisionJsonException>(() => DecisionJson.Read(large));

        Assert.Equal(DecisionJson.TooLarge, error.Message);
        Assert.Equal("request-1", DecisionJson.Read(large.AsSpan(0, DecisionJson.MaxBytes)).Id);
    }

    private static DecisionRecord HostileRecord()
    {
        return Records.With(
            question: "Q\r\n!d evil\u2028\u202E\"}",
            context: "\u0000ctx\\\"",
            titleB: "</script>\uFEFF",
            reason: "\n!d also evil",
            pro: "{\"version\":2}",
            con: "\t",
            decider: "ann\u2029");
    }

    private static string Change(string json, Action<JsonObject> change)
    {
        JsonObject root = JsonNode.Parse(json)!.AsObject();
        change(root);
        return root.ToJsonString();
    }

    private static void AssertSame(DecisionRecord expected, DecisionRecord actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Asker, actual.Asker);
        Assert.Equal(expected.Question, actual.Question);
        Assert.Equal(expected.Context, actual.Context);
        Assert.Equal(expected.Options.Count, actual.Options.Count);
        for (int i = 0; i < expected.Options.Count; i++)
        {
            Assert.Equal(expected.Options[i].Id, actual.Options[i].Id);
            Assert.Equal(expected.Options[i].Title, actual.Options[i].Title);
            Assert.Equal(expected.Options[i].Pros, actual.Options[i].Pros);
            Assert.Equal(expected.Options[i].Cons, actual.Options[i].Cons);
        }

        Assert.Equal(expected.Recommendation, actual.Recommendation);
        Assert.Equal(expected.Deciders, actual.Deciders);
        Assert.Equal(expected.Consulted, actual.Consulted);
        Assert.Equal(expected.Rule, actual.Rule);
        Assert.Equal(expected.Verdicts.Count, actual.Verdicts.Count);
        for (int i = 0; i < expected.Verdicts.Count; i++)
        {
            Assert.Equal(expected.Verdicts[i].Decider, actual.Verdicts[i].Decider);
            Assert.Equal(expected.Verdicts[i].OptionId, actual.Verdicts[i].OptionId);
            Assert.Equal(expected.Verdicts[i].At, actual.Verdicts[i].At);
            Assert.Equal(TimeSpan.Zero, actual.Verdicts[i].At.Offset);
            Assert.Equal(expected.Verdicts[i].Reason, actual.Verdicts[i].Reason);
        }

        Assert.Equal(expected.DecidedOption.Id, actual.DecidedOption.Id);
        Assert.Equal(expected.DecidedAt, actual.DecidedAt);
        Assert.Equal(TimeSpan.Zero, actual.DecidedAt.Offset);
        Assert.Equal(expected.ContextSource?.Note, actual.ContextSource?.Note);
        Assert.Equal(expected.ContextSource?.QuestionKey, actual.ContextSource?.QuestionKey);
    }
}
