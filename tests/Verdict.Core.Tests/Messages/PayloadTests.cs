using System.Text;
using Verdict.Core.Identity;
using Verdict.Core.Messages;

namespace Verdict.Core.Tests.Messages;

/// <summary>AC-11: the payload and record readers refuse unknown or duplicate properties, wrong types and unknown
/// enum values with fixed texts; records round-trip for draft, open and decided requests.</summary>
public sealed class PayloadTests
{
    private readonly FakeTimeProvider clock = new(Requests.Start);

    [Theory]
    [InlineData(RequestStatus.Draft)]
    [InlineData(RequestStatus.Open)]
    [InlineData(RequestStatus.Decided)]
    [InlineData(RequestStatus.Undecided)]
    [InlineData(RequestStatus.Withdrawn)]
    public void Record_RoundTrips(RequestStatus status)
    {
        DecisionRequest request = Requests.InStatus(clock, status);
        if (status == RequestStatus.Open)
        {
            request.AddComment(Requests.Eve, "Looks fine.");
        }

        DecisionRecord record = request.ToRecord();
        DecisionRequest back = DecisionRequest.FromRecord(record, clock);
        DecisionRecord reread = DecisionRecords.FromBytes(DecisionRecords.ToBytes(record));

        Assert.Equal(DecisionRecords.ToBytes(record), DecisionRecords.ToBytes(back.ToRecord()));
        Assert.Equal(DecisionRecords.ToBytes(record), DecisionRecords.ToBytes(reread));
        Assert.Equal(status, back.Status);
        Assert.Equal(request.DecidedOption?.Id, back.DecidedOption?.Id);
        Assert.Equal(request.Comments.Count, back.Comments.Count);
    }

    [Fact]
    public void Record_DecidedWithoutOption_Refused()
    {
        DecisionRecord decided = Requests.InStatus(clock, RequestStatus.Decided).ToRecord();
        DecisionRecord broken = Copy(decided, decidedOption: null);

        Assert.Equal(
            "The request record is not valid.",
            Assert.Throws<DecisionException>(() => DecisionRequest.FromRecord(broken, clock)).Message);
    }

    [Fact]
    public void Request_RoundTrips()
    {
        DecisionRequest open = Requests.Open(
            clock, DecisionRule.ConsultThenOwner, [Requests.Ann], [Requests.Eve], Requests.Start.AddDays(1));

        DecisionRequest read = RequestMessages.Read(Requests.Asker, RequestMessages.Payload(open), clock);

        Assert.Equal(DecisionRecords.ToBytes(open.ToRecord()), DecisionRecords.ToBytes(read.ToRecord()));
    }

    [Fact]
    public void Comment_RoundTrips()
    {
        CommentPayload read = CommentMessages.Read(CommentMessages.Payload("request-1", "c-1", "Hi\nthere"));

        Assert.Equal(("request-1", "c-1", "Hi\nthere"), (read.RequestId, read.CommentId, read.Text));
    }

    [Fact]
    public void Update_RoundTripsAndApplies()
    {
        DecisionRequest asker = Requests.Open(clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve]);
        DecisionRequest copy = RequestMessages.Read(Requests.Asker, RequestMessages.Payload(asker), clock);
        asker.AddComment(Requests.Eve, "Take b.");
        asker.GiveVerdict(Requests.Ann, "b", "cheaper");

        UpdatePayload update = UpdateMessages.Read(UpdateMessages.Payload(asker, 3));
        DecisionRequest applied = update.ApplyTo(copy, clock);

        Assert.Equal(3, update.Revision);
        Assert.Equal([Requests.Ann], update.Answered);
        Assert.Equal(RequestStatus.Decided, applied.Status);
        Assert.Equal("b", applied.DecidedOption!.Id);
        Assert.Equal("Take b.", Assert.Single(applied.Comments).Text);
        Assert.Empty(applied.Verdicts);
    }

    public static TheoryData<string, string> BadComments => new()
    {
        { "{\"requestId\":\"r\",\"commentId\":\"c\",\"text\":\"t\",\"extra\":1}", "unknown property" },
        { "{\"requestId\":\"r\",\"requestId\":\"r\",\"commentId\":\"c\",\"text\":\"t\"}", "duplicate property" },
        { "{\"requestId\":\"r\",\"commentId\":\"c\",\"text\":5}", "wrong type" },
        { "{\"requestId\":\"r\",\"commentId\":\"c\"}", "missing property" },
        { "{\"requestId\":\"r r\",\"commentId\":\"c\",\"text\":\"t\"}", "bad id" },
        { "[]", "not an object" },
        { "{", "not JSON" },
    };

    [Theory]
    [MemberData(nameof(BadComments))]
    public void Comment_Refused(string json, string why)
    {
        Assert.NotEmpty(why);
        Refused(CommentMessages.Error, () => CommentMessages.Read(Encoding.UTF8.GetBytes(json)));
    }

    [Theory]
    [InlineData("\"rule\":\"SingleOwner\"", "\"rule\":\"Quorum\"")]
    [InlineData("\"rule\":\"SingleOwner\"", "\"rule\":\"singleowner\"")]
    [InlineData("\"rule\":\"SingleOwner\"", "\"rule\":0")]
    [InlineData("\"outcome\":\"CloseUndecided\"", "\"outcome\":\"Later\"")]
    [InlineData("\"question\":", "\"question\":1,\"q\":")]
    [InlineData("\"id\":\"request-1\"", "\"id\":\"request-1\",\"id\":\"request-1\"")]
    [InlineData("\"id\":\"request-1\"", "\"id\":\"request-1\",\"asker\":\"x\"")]
    [InlineData("\"deciders\":[\"ann\"]", "\"deciders\":\"ann\"")]
    [InlineData("\"deadline\":null", "\"deadline\":\"tomorrow\"")]
    [InlineData("\"pros\":[\"fast\"]", "\"pros\":[\"fast\"],\"weight\":2")]
    public void Request_Refused(string valid, string broken)
    {
        DecisionRequest open = Requests.Open(clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve]);
        string json = Encoding.UTF8.GetString(RequestMessages.Payload(open));
        Assert.Contains(valid, json, StringComparison.Ordinal);
        byte[] payload = Encoding.UTF8.GetBytes(ReplaceFirst(json, valid, broken));

        Refused(RequestMessages.Error, () => RequestMessages.Read(Requests.Asker, payload, clock));
    }

    [Theory]
    [InlineData("\"revision\":2", "\"revision\":0")]
    [InlineData("\"revision\":2", "\"revision\":\"2\"")]
    [InlineData("\"status\":\"Open\"", "\"status\":\"Draft\"")]
    [InlineData("\"status\":\"Open\"", "\"status\":\"Closed\"")]
    [InlineData("\"answered\":[]", "\"answered\":[],\"verdicts\":[]")]
    [InlineData("\"answered\":[]", "\"answered\":[1]")]
    [InlineData("\"requestId\":\"request-1\"", "\"requestId\":\"request-1\",\"requestId\":\"request-2\"")]
    public void Update_Refused(string valid, string broken)
    {
        DecisionRequest open = Requests.Open(clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve]);
        string json = Encoding.UTF8.GetString(UpdateMessages.Payload(open, 2));
        Assert.Contains(valid, json, StringComparison.Ordinal);
        byte[] payload = Encoding.UTF8.GetBytes(ReplaceFirst(json, valid, broken));

        Refused(UpdateMessages.Error, () => UpdateMessages.Read(payload));
    }

    [Fact]
    public void Record_Refused_FixedText()
    {
        DecisionRecord record = Requests.InStatus(clock, RequestStatus.Decided).ToRecord();
        string json = Encoding.UTF8.GetString(DecisionRecords.ToBytes(record));

        foreach ((string valid, string broken) in new[]
        {
            ("\"status\":\"Decided\"", "\"status\":\"Done\""),
            ("\"status\":\"Decided\"", "\"status\":\"Decided\",\"status\":\"Decided\""),
            ("\"status\":\"Decided\"", "\"status\":\"Decided\",\"note\":1"),
            ("\"question\":\"Which database?\"", "\"question\":[]"),
        })
        {
            Assert.Contains(valid, json, StringComparison.Ordinal);
            byte[] bytes = Encoding.UTF8.GetBytes(ReplaceFirst(json, valid, broken));
            Refused(DecisionRecords.Error, () => DecisionRecords.FromBytes(bytes));
        }
    }

    private static void Refused(string expected, Action read)
    {
        IdentityException error = Assert.Throws<IdentityException>(read);
        Assert.Equal(expected, error.Message);
    }

    private static string ReplaceFirst(string text, string old, string replacement)
    {
        int at = text.IndexOf(old, StringComparison.Ordinal);
        return text[..at] + replacement + text[(at + old.Length)..];
    }

    private static DecisionRecord Copy(DecisionRecord record, string? decidedOption)
    {
        return new DecisionRecord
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
            DecidedOptionId = decidedOption,
            DecidedAt = record.DecidedAt,
        };
    }
}
