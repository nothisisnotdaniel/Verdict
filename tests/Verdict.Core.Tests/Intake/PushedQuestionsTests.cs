using System.Text;
using Verdict.Core.Identity;
using Verdict.Core.Intake;

namespace Verdict.Core.Tests.Intake;

/// <summary>Job 711 AC-1: a pushed question round-trips through its file bytes (0, 1 and 10 options); every other
/// shape and every out-of-bounds text is refused with the one fixed text; only <c>[A-Za-z0-9_-]{1,64}.json</c> names
/// are intake files.</summary>
public sealed class PushedQuestionsTests
{
    private const string Error = "The pushed question is not valid.";

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(10)]
    public void Read_Write_RoundTrips(int optionCount)
    {
        List<PushedOption> options = [];
        for (int i = 0; i < optionCount; i++)
        {
            options.Add(new PushedOption("Option " + i, ["fast", "small"], ["new"]));
        }

        PushedQuestion pushed = new("Which database?", new ContextSource("Projects/Queue.md", "q-12"), options);

        PushedQuestion read = PushedQuestions.Read(PushedQuestions.Write(pushed));

        Assert.Equal("Which database?", read.Question);
        Assert.Equal("Projects/Queue.md", read.Source.Note);
        Assert.Equal("q-12", read.Source.QuestionKey);
        Assert.Equal(optionCount, read.Options.Count);
        for (int i = 0; i < optionCount; i++)
        {
            Assert.Equal("Option " + i, read.Options[i].Title);
            Assert.Equal(["fast", "small"], read.Options[i].Pros);
            Assert.Equal(["new"], read.Options[i].Cons);
        }
    }

    [Fact]
    public void Write_HasTheDocumentedShape()
    {
        PushedQuestion pushed = new(
            "Q?", new ContextSource("a.md", "k1"), [new PushedOption("T", ["p"], ["c"])]);

        Assert.Equal(
            "{\"version\":1,\"question\":\"Q?\",\"note\":\"a.md\",\"questionKey\":\"k1\","
                + "\"options\":[{\"title\":\"T\",\"pros\":[\"p\"],\"cons\":[\"c\"]}]}",
            Encoding.UTF8.GetString(PushedQuestions.Write(pushed)));
    }

    public static TheoryData<string, string> BrokenShapes => new()
    {
        { "unknown property", "{\"version\":1,\"question\":\"Q?\",\"note\":\"a.md\",\"questionKey\":\"k1\",\"options\":[],\"x\":1}" },
        { "missing property", "{\"version\":1,\"question\":\"Q?\",\"note\":\"a.md\",\"options\":[]}" },
        { "duplicate property", "{\"version\":1,\"question\":\"Q?\",\"question\":\"Q?\",\"note\":\"a.md\",\"questionKey\":\"k1\",\"options\":[]}" },
        { "version 2", "{\"version\":2,\"question\":\"Q?\",\"note\":\"a.md\",\"questionKey\":\"k1\",\"options\":[]}" },
        { "version 0", "{\"version\":0,\"question\":\"Q?\",\"note\":\"a.md\",\"questionKey\":\"k1\",\"options\":[]}" },
        { "blank question", "{\"version\":1,\"question\":\"  \",\"note\":\"a.md\",\"questionKey\":\"k1\",\"options\":[]}" },
        { "blank option title", "{\"version\":1,\"question\":\"Q?\",\"note\":\"a.md\",\"questionKey\":\"k1\",\"options\":[{\"title\":\" \",\"pros\":[],\"cons\":[]}]}" },
        { "unknown option property", "{\"version\":1,\"question\":\"Q?\",\"note\":\"a.md\",\"questionKey\":\"k1\",\"options\":[{\"title\":\"T\",\"pros\":[],\"cons\":[],\"id\":\"o1\"}]}" },
        { "key with a space", "{\"version\":1,\"question\":\"Q?\",\"note\":\"a.md\",\"questionKey\":\"k 1\",\"options\":[]}" },
        { "note with a control character", "{\"version\":1,\"question\":\"Q?\",\"note\":\"a\\u0007.md\",\"questionKey\":\"k1\",\"options\":[]}" },
        { "blank note", "{\"version\":1,\"question\":\"Q?\",\"note\":\"\",\"questionKey\":\"k1\",\"options\":[]}" },
        { "not an object", "[]" },
        { "not JSON", "{\"version\":1," },
    };

    [Theory]
    [MemberData(nameof(BrokenShapes))]
    public void Read_BrokenShape_Refused(string why, string json)
    {
        Assert.False(string.IsNullOrEmpty(why));
        Refused(Encoding.UTF8.GetBytes(json));
    }

    [Fact]
    public void Read_ElevenOptions_Refused()
    {
        List<PushedOption> options = [];
        for (int i = 0; i < 11; i++)
        {
            options.Add(new PushedOption("Option " + i, [], []));
        }

        Refused(PushedQuestions.Write(Pushed(options)));
    }

    [Fact]
    public void Read_NoteOver255Characters_Refused()
    {
        string json = Encoding.UTF8.GetString(PushedQuestions.Write(Pushed([])))
            .Replace("\"note\":\"a.md\"", "\"note\":\"" + new string('n', 256) + "\"", StringComparison.Ordinal);

        Refused(Encoding.UTF8.GetBytes(json));
    }

    [Fact]
    public void Read_ProsAndConsOutOfBounds_Refused()
    {
        string[] twentyOne = Enumerable.Range(0, 21).Select(i => "pro " + i).ToArray();
        string[] twenty = Enumerable.Range(0, 20).Select(i => "pro " + i).ToArray();

        Assert.Equal(20, PushedQuestions.Read(PushedQuestions.Write(Pushed([new PushedOption("T", twenty, [])])))
            .Options[0].Pros.Count);
        Assert.Equal(500, PushedQuestions.Read(PushedQuestions.Write(
            Pushed([new PushedOption("T", [], [new string('c', 500)])]))).Options[0].Cons[0].Length);
        Refused(PushedQuestions.Write(Pushed([new PushedOption("T", twentyOne, [])])));
        Refused(PushedQuestions.Write(Pushed([new PushedOption("T", [], twentyOne)])));
        Refused(PushedQuestions.Write(Pushed([new PushedOption("T", [], [new string('c', 501)])])));
        Refused(PushedQuestions.Write(Pushed([new PushedOption("T", ["one\ntwo"], [])])));
        Refused(PushedQuestions.Write(Pushed([new PushedOption("T", ["tab\there"], [])])));
        Refused(PushedQuestions.Write(Pushed([new PushedOption("T", [" "], [])])));
    }

    [Fact]
    public void Read_OverMaxFileBytes_Refused()
    {
        PushedQuestion big = Pushed([]);
        byte[] bytes = PushedQuestions.Write(new PushedQuestion(
            new string('q', PushedQuestions.MaxFileBytes), big.Source, []));

        Assert.True(bytes.Length > 65536);
        Refused(bytes);
    }

    [Theory]
    [InlineData("a1.json", true)]
    [InlineData("A-b_9.json", true)]
    [InlineData("a1.tmp", false)]
    [InlineData(".hidden.json", false)]
    [InlineData(".json", false)]
    [InlineData("x/../y.json", false)]
    [InlineData("x\\y.json", false)]
    [InlineData("a1.JSON", false)]
    [InlineData("a 1.json", false)]
    [InlineData("a1.json.tmp", false)]
    public void IsFileName_AcceptsOnlyPlainJsonNames(string name, bool expected)
    {
        Assert.Equal(expected, PushedQuestions.IsFileName(name));
    }

    [Fact]
    public void IsFileName_StemOf1To64Characters()
    {
        Assert.True(PushedQuestions.IsFileName(new string('a', 64) + ".json"));
        Assert.False(PushedQuestions.IsFileName(new string('a', 65) + ".json"));
        Assert.False(PushedQuestions.IsFileName(null));
    }

    private static PushedQuestion Pushed(IReadOnlyList<PushedOption> options)
    {
        return new PushedQuestion("Q?", new ContextSource("a.md", "k1"), options);
    }

    private static void Refused(byte[] bytes)
    {
        IdentityException error = Assert.Throws<IdentityException>(() => PushedQuestions.Read(bytes));
        Assert.Equal(Error, error.Message);
    }
}
