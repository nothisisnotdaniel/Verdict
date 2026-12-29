using System.Text;
using System.Text.RegularExpressions;
using Verdict.Core.Identity;
using Verdict.Core.Intake;

namespace Verdict.Core.Tests.Intake;

/// <summary>Job 1105: the status file format (AC-3, AC-6, AC-7), its documentation (AC-4) and the rule that derives a
/// request's status (AC-5, AC-8).</summary>
public sealed class QuestionStatusesTests
{
    private const string Error = "The question status is not valid.";

    private const string OpenFile =
        "{\"version\":1,\"note\":\"a.md\",\"questionKey\":\"k1\",\"request\":\"r1\",\"round\":1,\"state\":\"open\","
        + "\"verdictsGiven\":1,\"verdictsNeeded\":3,\"due\":null,\"updated\":\"2026-12-15T09:00:00.0000000+00:00\"}";

    private static readonly DateTimeOffset Now = Requests.Start;

    private static readonly ContextSource Source = new("Projects/Queue.md", "q-12");

    // AC-6: every state reads back as it was written.
    [Theory]
    [InlineData(QuestionState.Draft)]
    [InlineData(QuestionState.Open)]
    [InlineData(QuestionState.Decided)]
    [InlineData(QuestionState.Undecided)]
    [InlineData(QuestionState.Withdrawn)]
    [InlineData(QuestionState.Superseded)]
    [InlineData(QuestionState.Discarded)]
    public void Read_Write_RoundTrips(QuestionState state)
    {
        bool open = state == QuestionState.Open;
        QuestionStatus status = new(
            Source, "Ab_-9", 2, state, open ? 1 : null, open ? 3 : null, open ? Now.AddDays(3) : null, Now);

        QuestionStatus read = QuestionStatuses.Read(QuestionStatuses.Write(status));

        Assert.True(read.SaysTheSameAs(status));
        Assert.Equal((state, 2, "Ab_-9"), (read.State, read.Round, read.Request));
        Assert.Equal(("Projects/Queue.md", "q-12"), (read.Source.Note, read.Source.QuestionKey));
        Assert.Equal((status.VerdictsGiven, status.VerdictsNeeded), (read.VerdictsGiven, read.VerdictsNeeded));
        Assert.Equal(status.Due, read.Due);
        Assert.Equal(Now, read.Updated);
    }

    // AC-2, AC-7: exactly the ten properties; the due date is null when there is none.
    [Fact]
    public void Write_HasTheDocumentedShape()
    {
        QuestionStatus status = new(
            new ContextSource("a.md", "k1"), "r1", 1, QuestionState.Open, 1, 3, null, Now);

        // The writer escapes "+" as \u002B.
        Assert.Equal(
            OpenFile,
            Encoding.UTF8.GetString(QuestionStatuses.Write(status)).Replace("\\u002B", "+", StringComparison.Ordinal));
        Assert.Equal(QuestionState.Open, QuestionStatuses.Read(Encoding.UTF8.GetBytes(OpenFile)).State);
    }

    // AC-6: the longest note (each character escaped), key and id and the largest numbers fit in the limit.
    [Fact]
    public void Write_LargestStatus_FitsInTheLimit()
    {
        DateTimeOffset latest = new(DateTime.MaxValue.AddDays(-1), TimeSpan.FromHours(14));
        QuestionStatus status = new(
            new ContextSource(new string('ü', ContextSource.MaxNoteLength), new string('k', 100)),
            new string('r', 64), int.MaxValue, QuestionState.Open, int.MaxValue, int.MaxValue, latest, latest);

        byte[] bytes = QuestionStatuses.Write(status);

        Assert.True(bytes.Length <= QuestionStatuses.MaxFileBytes, $"{bytes.Length} bytes");
        Assert.True(QuestionStatuses.Read(bytes).SaysTheSameAs(status));
    }

    public static TheoryData<string, string, string> Refused => new()
    {
        { "broken JSON", "\"version\":1,", "\"version\":" },
        { "missing property", "\"round\":1,", "" },
        { "missing due", "\"due\":null,", "" },
        { "unknown property", "\"round\":1,", "\"round\":1,\"question\":\"Q?\"," },
        { "repeated property", "\"round\":1,", "\"round\":1,\"round\":1," },
        { "version 0", "\"version\":1", "\"version\":0" },
        { "version 2", "\"version\":1", "\"version\":2" },
        { "version as text", "\"version\":1", "\"version\":\"1\"" },
        { "unknown state", "\"open\"", "\"closed\"" },
        { "state in upper case", "\"open\"", "\"Open\"" },
        { "blank note", "\"a.md\"", "\" \"" },
        { "control character in the note", "\"a.md\"", "\"a\\nb\"" },
        { "bad key", "\"k1\"", "\"k 1\"" },
        { "empty id", "\"r1\"", "\"\"" },
        { "id with a path", "\"r1\"", "\"../r1\"" },
        { "id of 65 characters", "\"r1\"", "\"" + new string('r', 65) + "\"" },
        { "round 0", "\"round\":1", "\"round\":0" },
        { "null round", "\"round\":1", "\"round\":null" },
        { "open without given", "\"verdictsGiven\":1", "\"verdictsGiven\":null" },
        { "open without needed", "\"verdictsNeeded\":3", "\"verdictsNeeded\":null" },
        { "needed 0", "\"verdictsGiven\":1,\"verdictsNeeded\":3", "\"verdictsGiven\":0,\"verdictsNeeded\":0" },
        { "given below 0", "\"verdictsGiven\":1", "\"verdictsGiven\":-1" },
        { "given above needed", "\"verdictsGiven\":1", "\"verdictsGiven\":4" },
        { "counts when decided", "\"open\"", "\"decided\"" },
        {
            "due when decided",
            "\"open\",\"verdictsGiven\":1,\"verdictsNeeded\":3,\"due\":null",
            "\"decided\",\"verdictsGiven\":null,\"verdictsNeeded\":null,\"due\":\"2026-12-16T09:00:00+00:00\""
        },
        { "due not a time", "\"due\":null", "\"due\":\"tomorrow\"" },
        { "null updated", "\"2026-12-15T09:00:00.0000000+00:00\"", "null" },
    };

    // AC-3, AC-6: one change to a valid file is refused with the one fixed text.
    [Theory]
    [MemberData(nameof(Refused))]
    public void Read_Refuses(string what, string old, string changed)
    {
        Assert.Contains(old, OpenFile, StringComparison.Ordinal);
        string json = OpenFile.Replace(old, changed, StringComparison.Ordinal);

        IdentityException error = Assert.Throws<IdentityException>(
            () => QuestionStatuses.Read(Encoding.UTF8.GetBytes(json)));

        Assert.True(error.Message == Error, what);
    }

    // AC-3, AC-6: a valid status padded to the limit is read; one byte more is refused.
    [Fact]
    public void Read_OverTheLimit_Refused()
    {
        byte[] atLimit = Encoding.UTF8.GetBytes(OpenFile.PadRight(QuestionStatuses.MaxFileBytes));
        byte[] over = Encoding.UTF8.GetBytes(OpenFile.PadRight(QuestionStatuses.MaxFileBytes + 1));

        Assert.Equal(1, QuestionStatuses.Read(atLimit).VerdictsGiven);
        Assert.Equal(Error, Assert.Throws<IdentityException>(() => QuestionStatuses.Read(over)).Message);
    }

    [Theory]
    [InlineData("Ab_-9.json", true)]
    [InlineData(".json", false)]
    [InlineData("a.tmp", false)]
    [InlineData("a.JSON", false)]
    [InlineData("a b.json", false)]
    [InlineData("../a.json", false)]
    [InlineData(null, false)]
    public void IsFileName_TakesARequestIdPlusJson(string? name, bool expected)
    {
        Assert.Equal(expected, QuestionStatuses.IsFileName(name));
        Assert.True(QuestionStatuses.IsFileName(new string('a', 64) + ".json"));
        Assert.False(QuestionStatuses.IsFileName(new string('a', 65) + ".json"));
    }

    // AC-5: only a decided request of the same asker that names this id and round makes a decision superseded.
    [Theory]
    [InlineData(RequestStatus.Open, 1, "asker", QuestionState.Decided)]
    [InlineData(RequestStatus.Undecided, 1, "asker", QuestionState.Decided)]
    [InlineData(RequestStatus.Withdrawn, 1, "asker", QuestionState.Decided)]
    [InlineData(RequestStatus.Decided, 2, "asker", QuestionState.Decided)]
    [InlineData(RequestStatus.Decided, 1, "stranger", QuestionState.Decided)]
    [InlineData(RequestStatus.Decided, 1, "asker", QuestionState.Superseded)]
    public void Of_Superseded_NeedsADecidedSuccessor(
        RequestStatus status, int round, string asker, QuestionState expected)
    {
        FakeTimeProvider clock = new(Now);
        RequestRecord old = Record(clock, "old", Requests.Asker, RequestStatus.Decided, null);
        RequestRecord next = Record(clock, "new", new ParticipantId(asker), status, new DecisionRef("old", round));

        Assert.Equal(expected, QuestionStatuses.Of(old, [old, next], Now)!.State);
    }

    // AC-8: a request without a Context source has no status.
    [Fact]
    public void Of_NoSource_Null()
    {
        RequestRecord record = Requests.InStatus(new FakeTimeProvider(Now), RequestStatus.Open).ToRecord();

        Assert.Null(QuestionStatuses.Of(record, [record], Now));
    }

    // AC-4: the docs name every state and property, their example is a valid file, and CLAUDE.md lists them.
    [Fact]
    public void Docs_DescribeTheFormat()
    {
        string docs = RepoFiles.ReadText("docs", "context-status.md");

        Assert.Contains("(docs/context-status.md)", RepoFiles.ReadText("CLAUDE.md"), StringComparison.Ordinal);
        foreach (QuestionState state in Enum.GetValues<QuestionState>())
        {
            Assert.Contains("`" + state.ToString().ToLowerInvariant() + "`", docs, StringComparison.Ordinal);
        }

        foreach (Match property in Regex.Matches(OpenFile, "\"([A-Za-z]+)\":"))
        {
            Assert.Contains("`" + property.Groups[1].Value + "`", docs, StringComparison.Ordinal);
        }

        Match example = Regex.Match(docs, "```json\n(.*?)```", RegexOptions.Singleline);
        Assert.True(example.Success);
        QuestionStatus read = QuestionStatuses.Read(Encoding.UTF8.GetBytes(example.Groups[1].Value));
        Assert.Equal(QuestionState.Open, read.State);
    }

    private static RequestRecord Record(
        FakeTimeProvider clock, string id, ParticipantId asker, RequestStatus status, DecisionRef? supersedes)
    {
        DecisionRequest request = new(id, asker, clock);
        request.SetQuestion("Which database?");
        request.SetOptions([Requests.OptionA, Requests.OptionB]);
        request.SetDeciders([Requests.Ann]);
        request.SetDeadline(Now.AddHours(1));
        request.SetContextSource(Source);
        request.SetSupersedes(supersedes);
        request.Open(Now);
        switch (status)
        {
            case RequestStatus.Decided:
                request.GiveVerdict(Requests.Ann, "a");
                break;
            case RequestStatus.Undecided:
                request.CheckDeadline(Now.AddHours(1));
                break;
            case RequestStatus.Withdrawn:
                request.Withdraw();
                break;
        }

        Assert.Equal(status, request.Status);
        return request.ToRecord();
    }
}
