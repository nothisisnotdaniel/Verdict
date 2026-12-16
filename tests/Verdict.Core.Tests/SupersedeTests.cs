using Verdict.Core.Messages;

namespace Verdict.Core.Tests;

/// <summary>Job 709 AC-3 and AC-4: a draft can name the decision it supersedes; the reference survives the record
/// and its JSON, and an older record without it reads as superseding nothing.</summary>
public sealed class SupersedeTests
{
    private readonly FakeTimeProvider clock = new(Requests.Start);

    // AC-3
    [Fact]
    public void SetSupersedes_Draft_SetsAndClears()
    {
        DecisionRequest request = Requests.Draft(clock);

        request.SetSupersedes(new DecisionRef("old-request", 2));
        Assert.Equal(new DecisionRef("old-request", 2), request.Supersedes);

        request.SetSupersedes(null);
        Assert.Null(request.Supersedes);
    }

    // AC-3
    [Theory]
    [InlineData(RequestStatus.Open)]
    [InlineData(RequestStatus.Decided)]
    [InlineData(RequestStatus.Withdrawn)]
    public void SetSupersedes_NotDraft_Refused(RequestStatus status)
    {
        DecisionRequest request = Requests.InStatus(clock, status);

        DecisionException error = Requests.Refused(request, r => r.SetSupersedes(new DecisionRef("old", 1)));

        Assert.Equal("The request can be changed only while it is a draft.", error.Message);
    }

    // AC-3
    [Fact]
    public void SetSupersedes_Itself_Refused()
    {
        DecisionRequest request = Requests.Draft(clock);

        DecisionException error = Requests.Refused(request, r => r.SetSupersedes(new DecisionRef(r.Id, 1)));

        Assert.Equal("A request cannot supersede itself.", error.Message);
    }

    [Fact]
    public void DecisionRef_BadValues_Refused()
    {
        Assert.Throws<ArgumentException>(() => new DecisionRef(" ", 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecisionRef("old", 0));
    }

    // AC-4
    [Fact]
    public void Record_RoundTripsSupersedes()
    {
        DecisionRequest request = Requests.Draft(clock);
        request.SetSupersedes(new DecisionRef("old-request", 3));
        request.Open(Requests.Start);

        RequestRecord reread = RequestRecords.FromBytes(RequestRecords.ToBytes(request.ToRecord()));
        DecisionRequest back = DecisionRequest.FromRecord(reread, clock);

        Assert.Equal(new DecisionRef("old-request", 3), reread.Supersedes);
        Assert.Equal(new DecisionRef("old-request", 3), back.Supersedes);
        Assert.Equal(Requests.Snapshot(request), Requests.Snapshot(back));
    }

    // AC-4
    [Fact]
    public void FromRecord_SupersedesItself_Refused()
    {
        RequestRecord record = Requests.InStatus(clock, RequestStatus.Open).ToRecord();
        RequestRecord bad = new()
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
            Supersedes = new DecisionRef(record.Id, 1),
        };

        DecisionException error = Assert.Throws<DecisionException>(() => DecisionRequest.FromRecord(bad, clock));

        Assert.Equal("The request record is not valid.", error.Message);
    }
}
