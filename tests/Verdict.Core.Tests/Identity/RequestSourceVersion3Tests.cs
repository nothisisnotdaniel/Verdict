using System.Text;
using System.Text.Json;
using Verdict.Core.Identity;
using Verdict.Core.Messages;
using Verdict.Identity;

namespace Verdict.Core.Tests.Identity;

/// <summary>Job 851: a version 3 <c>requests.json</c> whose records carry a real <c>contextSource</c> (the older
/// tests load version 3 with a null source): the source is read, a source that breaks the
/// <see cref="ContextSource"/> rules is refused, and the source survives a load and a save.</summary>
public sealed class RequestSourceVersion3Tests : IDisposable
{
    private const string Note = "Notes/Plan.md";
    private const string QuestionKey = "q:1.a_b-c";
    private const string Suffix = ",\"round\":1,\"pastRounds\":[],\"supersedes\":null,\"suggestions\":[]," +
        "\"argumentsChangedAt\":null}";

    private readonly TempFolder temp = new();

    public void Dispose()
    {
        temp.Dispose();
    }

    // AC-3: the record reader and the file load give back the same note and question key.
    [Fact]
    public void Version3_RealSource_Read()
    {
        string record = Version3Record(Note, QuestionKey);
        using JsonDocument document = JsonDocument.Parse(record);

        RequestRecord read = RequestRecords.ReadVersion3(document.RootElement);

        Assert.Equal((Note, QuestionKey), (read.ContextSource!.Note, read.ContextSource.QuestionKey));
        Assert.Equal(1, read.Round);
        WriteVersion3File();
        StoredRequest stored = Assert.Single(new RequestStore(temp.Path).Load());
        Assert.Equal((Note, QuestionKey), (stored.Record.ContextSource!.Note, stored.Record.ContextSource.QuestionKey));
    }

    // AC-4: a note or a key that breaks the ContextSource rules is refused with the record error.
    [Theory]
    [InlineData("", QuestionKey)]
    [InlineData("   ", QuestionKey)]
    [InlineData("tooLong", QuestionKey)]
    [InlineData("bad\\u0007note", QuestionKey)]
    [InlineData(Note, "")]
    [InlineData(Note, "has space")]
    [InlineData(Note, "bad/char")]
    [InlineData(Note, "tooLongKey")]
    public void Version3_BadSource_Refused(string note, string key)
    {
        if (note == "tooLong")
        {
            note = new string('n', ContextSource.MaxNoteLength + 1);
        }

        if (key == "tooLongKey")
        {
            key = new string('k', 101);
        }

        using JsonDocument document = JsonDocument.Parse(Version3Record(note, key));

        Assert.Equal(
            RequestRecords.Error,
            Assert.Throws<IdentityException>(() => RequestRecords.ReadVersion3(document.RootElement)).Message);
    }

    // AC-5: the version 3 file loads, is saved as the current version, and loads again with the same source.
    [Fact]
    public void Version3_RealSource_SurvivesLoadAndSave()
    {
        WriteVersion3File();
        RequestStore store = new(temp.Path);
        IReadOnlyList<StoredRequest> loaded = store.Load();

        store.Save(loaded);

        string saved = File.ReadAllText(Path.Combine(temp.Path, RequestStore.FileName));
        Assert.StartsWith("{\"version\":" + RequestStore.Version + ",", saved, StringComparison.Ordinal);
        StoredRequest again = Assert.Single(new RequestStore(temp.Path).Load());
        Assert.Equal((Note, QuestionKey), (again.Record.ContextSource!.Note, again.Record.ContextSource.QuestionKey));
    }

    private static DecisionRequest Request()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Open(clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve]);
        return request;
    }

    private static RequestRecord WithSource(RequestRecord record)
    {
        return new RequestRecord
        {
            Id = record.Id,
            Asker = record.Asker,
            Status = record.Status,
            Question = record.Question,
            Context = record.Context,
            Options = record.Options,
            Recommendation = record.Recommendation,
            Deciders = record.Deciders,
            Consulted = record.Consulted,
            Rule = record.Rule,
            Deadline = record.Deadline,
            DeadlineOutcome = record.DeadlineOutcome,
            Comments = record.Comments,
            Verdicts = record.Verdicts,
            DecidedOptionId = record.DecidedOptionId,
            DecidedAt = record.DecidedAt,
            EscalatedAt = record.EscalatedAt,
            DecidedByAsker = record.DecidedByAsker,
            ContextSource = new ContextSource(Note, QuestionKey),
        };
    }

    /// <summary>The record JSON as version 3 wrote it, with <paramref name="note"/> and <paramref name="key"/> in
    /// the source (JSON-escaped text is passed as is, so a control character is written as an escape).</summary>
    private static string Version3Record(string note, string key)
    {
        string json = Encoding.UTF8.GetString(RequestRecords.ToBytes(WithSource(Request().ToRecord())));
        Assert.EndsWith(Suffix, json, StringComparison.Ordinal);
        string source = "\"contextSource\":{\"note\":\"" + Note + "\",\"question\":\"" + QuestionKey + "\"}";
        Assert.Contains(source, json, StringComparison.Ordinal);
        return json[..^Suffix.Length].Replace(
            source, "\"contextSource\":{\"note\":\"" + note + "\",\"question\":\"" + key + "\"}",
            StringComparison.Ordinal) + "}";
    }

    private void WriteVersion3File()
    {
        string path = Path.Combine(temp.Path, RequestStore.FileName);
        new RequestStore(temp.Path).Save(
        [
            new StoredRequest
            {
                Record = WithSource(Request().ToRecord()),
                At = Requests.Start,
                Revision = 2,
                CommentIds = [],
                Answered = [],
                OwnVerdict = null,
                Deliveries = [],
                Reminded = null,
                Reopened = null,
            },
        ]);
        string json = File.ReadAllText(path);
        string record = Encoding.UTF8.GetString(RequestRecords.ToBytes(WithSource(Request().ToRecord())));
        Assert.Contains(record, json, StringComparison.Ordinal);
        string three = json
            .Replace(record, Version3Record(Note, QuestionKey), StringComparison.Ordinal)
            .Replace(",\"reopened\":null,\"droppedComments\":[]", "", StringComparison.Ordinal)
            .Replace("\"version\":" + RequestStore.Version, "\"version\":3", StringComparison.Ordinal);
        File.Delete(path);
        File.WriteAllText(path, three);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }
}
