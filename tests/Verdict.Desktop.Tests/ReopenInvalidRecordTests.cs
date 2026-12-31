using System.Reflection;
using Verdict.Core;
using Verdict.Core.Messages;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 851: <see cref="VerdictApp.Reopen"/> on a stored record that loads but fails
/// <see cref="DecisionRequest.FromRecord"/> returns the record error text, does not throw, and changes nothing.</summary>
public sealed class ReopenInvalidRecordTests : IDisposable
{
    private readonly Trio trio = new();

    public void Dispose()
    {
        trio.Dispose();
    }

    // AC-1, AC-2: the constructor refuses such a record, so the app's list is changed after it started (reflection
    // on the private requests field); the record supersedes itself, which the file reader accepts and FromRecord
    // refuses.
    [Fact]
    public async Task Reopen_RecordFailsFromRecord_ReturnsErrorText_ChangesNothing()
    {
        string key = await trio.AskAsync();
        string folder = trio.Net.FolderOf("Alice");
        string file = Path.Combine(folder, RequestStore.FileName);
        List<StoredRequest> requests = RequestsOf(trio.A);
        StoredRequest good = Assert.Single(requests);
        requests[0] = new StoredRequest
        {
            Record = SupersedingItself(good.Record),
            At = good.At,
            Revision = good.Revision,
            CommentIds = good.CommentIds,
            Answered = good.Answered,
            OwnVerdict = good.OwnVerdict,
            Deliveries = good.Deliveries,
            Reminded = good.Reminded,
            Reopened = good.Reopened,
        };
        byte[] before = File.ReadAllBytes(file);
        int sentBefore = new FileOutboxStore(folder).Items.Count;

        string? result = null;
        Exception? thrown = Record.Exception(() => result = trio.A.Reopen(key, null));

        Assert.Null(thrown);
        Assert.Equal(RequestRecords.Error, result);
        Assert.Equal("The request record is not valid.", result);
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.Equal(sentBefore, new FileOutboxStore(folder).Items.Count);
    }

    private static List<StoredRequest> RequestsOf(VerdictApp app)
    {
        FieldInfo field = typeof(RequestService).GetField("requests", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("RequestService has no requests field.");
        return (List<StoredRequest>)field.GetValue(app.Service)!;
    }

    private static RequestRecord SupersedingItself(RequestRecord record)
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
            Round = record.Round,
            PastRounds = record.PastRounds,
            Supersedes = new DecisionRef(record.Id, 1),
            ContextSource = record.ContextSource,
            Suggestions = record.Suggestions,
            ArgumentsChangedAt = record.ArgumentsChangedAt,
        };
    }
}
