using System.Globalization;
using System.Text;
using System.Text.Json;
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

        RequestRecord record = request.ToRecord();
        DecisionRequest back = DecisionRequest.FromRecord(record, clock);
        RequestRecord reread = RequestRecords.FromBytes(RequestRecords.ToBytes(record));

        Assert.Equal(RequestRecords.ToBytes(record), RequestRecords.ToBytes(back.ToRecord()));
        Assert.Equal(RequestRecords.ToBytes(record), RequestRecords.ToBytes(reread));
        Assert.Equal(status, back.Status);
        Assert.Equal(request.DecidedOption?.Id, back.DecidedOption?.Id);
        Assert.Equal(request.Comments.Count, back.Comments.Count);
    }

    [Fact]
    public void Record_DecidedWithoutOption_Refused()
    {
        RequestRecord decided = Requests.InStatus(clock, RequestStatus.Decided).ToRecord();
        RequestRecord broken = Requests.Copy(
            decided, decided.Status, null, decided.DecidedAt, decided.EscalatedAt, decided.DecidedByAsker);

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

        Assert.Equal(RequestRecords.ToBytes(open.ToRecord()), RequestRecords.ToBytes(read.ToRecord()));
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

    // Job 709 AC-12: an update carries the round, the past rounds (without verdicts) and the deadline; a
    // participant's copy takes the new round and the earlier decision, with no verdicts.
    [Fact]
    public void Update_NewRound_Applies()
    {
        DecisionRequest asker = Requests.Open(
            clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve], Requests.Start.AddHours(1));
        DecisionRequest copy = RequestMessages.Read(Requests.Asker, RequestMessages.Payload(asker), clock);
        asker.GiveVerdict(Requests.Ann, "b", "cheaper");
        copy = UpdateMessages.Read(UpdateMessages.Payload(asker, 1)).ApplyTo(copy, clock);
        asker.Reopen(Requests.Start.AddMinutes(30), Requests.Start.AddDays(3));

        byte[] payload = UpdateMessages.Payload(asker, 2);
        using (JsonDocument document = JsonDocument.Parse(payload))
        {
            JsonElement past = Assert.Single(document.RootElement.GetProperty("pastRounds").EnumerateArray().ToList());
            Assert.Equal(
                ["round", "decidedOption", "decidedAt"], past.EnumerateObject().Select(property => property.Name));
            Assert.Equal(2, document.RootElement.GetProperty("round").GetInt32());
        }

        UpdatePayload update = UpdateMessages.Read(payload);
        DecisionRequest applied = update.ApplyTo(copy, clock);

        Assert.Equal(2, applied.Round);
        Assert.Equal(RequestStatus.Open, applied.Status);
        Assert.Equal(Requests.Start.AddDays(3), applied.Deadline);
        DecisionRound round = Assert.Single(applied.PastRounds);
        Assert.Equal((1, "b"), (round.Round, round.DecidedOptionId));
        Assert.Empty(round.Verdicts);
        Assert.Empty(applied.Verdicts);
        Assert.Null(applied.DecidedOption);
    }

    // Job 709 AC-12: an update for an older round than the copy holds is refused.
    [Fact]
    public void Update_OlderRound_Refused()
    {
        DecisionRequest asker = Requests.Open(clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve]);
        byte[] roundOne = UpdateMessages.Payload(asker, 1);
        asker.GiveVerdict(Requests.Ann, "b", null);
        asker.Reopen(Requests.Start.AddMinutes(30), null);
        DecisionRequest copy = RequestMessages.Read(
            Requests.Asker, RequestMessages.Payload(Requests.Open(
                clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve])), clock);
        copy = UpdateMessages.Read(UpdateMessages.Payload(asker, 2)).ApplyTo(copy, clock);

        DecisionException error = Assert.Throws<DecisionException>(
            () => UpdateMessages.Read(roundOne).ApplyTo(copy, clock));

        Assert.Equal("The update is for an older round.", error.Message);
    }

    // Job 709 AC-12: the update reader needs the round fields with the right shapes.
    [Theory]
    [InlineData("\"round\":1", "\"round\":0")]
    [InlineData("\"round\":1", "\"round\":\"1\"")]
    [InlineData(",\"round\":1", "")]
    [InlineData(",\"pastRounds\":[]", "")]
    [InlineData("\"pastRounds\":[]", "\"pastRounds\":[{\"round\":1}]")]
    [InlineData(
        "\"pastRounds\":[]",
        "\"pastRounds\":[{\"round\":0,\"decidedOption\":\"a\",\"decidedAt\":\"2026-12-15T09:00:00Z\"}]")]
    public void Update_Rounds_Refused(string valid, string broken)
    {
        DecisionRequest open = Requests.Open(clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve]);
        string json = Encoding.UTF8.GetString(UpdateMessages.Payload(open, 2));
        Assert.Contains(valid, json, StringComparison.Ordinal);
        byte[] payload = Encoding.UTF8.GetBytes(ReplaceFirst(json, valid, broken));

        Refused(UpdateMessages.Error, () => UpdateMessages.Read(payload));
    }

    // Job 709 AC-12 (amended): "deadline" is always present, a time string or null; anything else is refused.
    [Theory]
    [InlineData(",\"deadline\":null", "")]
    [InlineData("\"deadline\":null", "\"deadline\":5")]
    [InlineData("\"deadline\":null", "\"deadline\":false")]
    [InlineData("\"deadline\":null", "\"deadline\":{}")]
    [InlineData("\"deadline\":null", "\"deadline\":[]")]
    [InlineData("\"deadline\":null", "\"deadline\":\"tomorrow\"")]
    [InlineData("\"deadline\":null", "\"deadline\":\"\"")]
    [InlineData("\"deadline\":null", "\"deadline\":null,\"deadline\":null")]
    public void Update_Deadline_Refused(string valid, string broken)
    {
        DecisionRequest open = Requests.Open(clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve]);
        string json = Encoding.UTF8.GetString(UpdateMessages.Payload(open, 2));
        Assert.Contains(valid, json, StringComparison.Ordinal);
        byte[] payload = Encoding.UTF8.GetBytes(ReplaceFirst(json, valid, broken));

        Refused(UpdateMessages.Error, () => UpdateMessages.Read(payload));
    }

    // Job 709 AC-12 (amended): the update's deadline is written as the request payload's is, and replaces the
    // copy's deadline also within the same round (a new time, or null for none).
    [Fact]
    public void Update_SameRound_ReplacesDeadline()
    {
        DateTimeOffset first = Requests.Start.AddDays(1);
        DateTimeOffset later = Requests.Start.AddDays(2);
        DecisionRequest asker = Requests.Open(
            clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve], first);
        DecisionRequest copy = RequestMessages.Read(Requests.Asker, RequestMessages.Payload(asker), clock);
        string json = Encoding.UTF8.GetString(UpdateMessages.Payload(asker, 2));
        string written = DeadlineJson(first);
        Assert.Contains(written, json, StringComparison.Ordinal);
        Assert.Contains(written, Encoding.UTF8.GetString(RequestMessages.Payload(asker)), StringComparison.Ordinal);

        string moved = ReplaceFirst(json, written, DeadlineJson(later));
        DecisionRequest applied = UpdateMessages.Read(Encoding.UTF8.GetBytes(moved)).ApplyTo(copy, clock);
        string removed = ReplaceFirst(json, written, "\"deadline\":null");
        DecisionRequest cleared = UpdateMessages.Read(Encoding.UTF8.GetBytes(removed)).ApplyTo(applied, clock);

        Assert.Equal((1, later), (applied.Round, applied.Deadline));
        Assert.Equal((1, (DateTimeOffset?)null), (cleared.Round, cleared.Deadline));
        Assert.Equal(first, copy.Deadline);
    }

    // Job 709 AC-12 (amended): a deadline that the update's escalation does not fit (escalated before it) is
    // refused by FromRecord and leaves the copy unchanged.
    [Fact]
    public void Update_DeadlineAfterEscalation_Refused()
    {
        DecisionRequest asker = AskerDecided();
        DecisionRequest copy = RequestMessages.Read(Requests.Asker, RequestMessages.Payload(Escalating()), clock);
        string before = Requests.Snapshot(copy);
        string json = Encoding.UTF8.GetString(UpdateMessages.Payload(asker, 4));
        string written = DeadlineJson(Requests.Start.AddHours(1));
        Assert.Contains(written, json, StringComparison.Ordinal);
        string later = ReplaceFirst(json, written, DeadlineJson(Requests.Start.AddHours(2)));
        UpdatePayload update = UpdateMessages.Read(Encoding.UTF8.GetBytes(later));

        DecisionException error = Assert.Throws<DecisionException>(() => update.ApplyTo(copy, clock));

        Assert.Equal("The request record is not valid.", error.Message);
        Assert.Equal(before, Requests.Snapshot(copy));
    }

    // Job 708 AC-4: a record with escalation and an asker decision round-trips through JSON.
    [Fact]
    public void Record_EscalatedDecidedByAsker_RoundTrips()
    {
        RequestRecord record = AskerDecided().ToRecord();

        RequestRecord reread = RequestRecords.FromBytes(RequestRecords.ToBytes(record));

        Assert.Equal(Requests.Start.AddHours(1), reread.EscalatedAt);
        Assert.True(reread.DecidedByAsker);
        Assert.Equal(RequestRecords.ToBytes(record), RequestRecords.ToBytes(reread));
        Assert.Equal(
            Requests.Snapshot(AskerDecided()), Requests.Snapshot(DecisionRequest.FromRecord(reread, clock)));
    }

    // Job 708 AC-4: the record reader needs both new properties, with the right types.
    [Theory]
    [InlineData(",\"escalatedAt\":null", "")]
    [InlineData(",\"decidedByAsker\":false", "")]
    [InlineData("\"decidedByAsker\":false", "\"decidedByAsker\":0")]
    [InlineData("\"escalatedAt\":null", "\"escalatedAt\":\"soon\"")]
    [InlineData("\"decidedByAsker\":false", "\"decidedByAsker\":false,\"remindedAt\":null")]
    public void Record_DeadlineState_Refused(string valid, string broken)
    {
        RequestRecord record = Requests.InStatus(clock, RequestStatus.Open).ToRecord();
        string json = Encoding.UTF8.GetString(RequestRecords.ToBytes(record));
        Assert.Contains(valid, json, StringComparison.Ordinal);
        byte[] bytes = Encoding.UTF8.GetBytes(ReplaceFirst(json, valid, broken));

        Refused(RequestRecords.Error, () => RequestRecords.FromBytes(bytes));
    }

    // Job 708 AC-4: an update carries escalation and the asker's decision to the participant's copy.
    [Fact]
    public void Update_EscalatedDecidedByAsker_Applies()
    {
        DecisionRequest asker = AskerDecided();
        DecisionRequest copy = RequestMessages.Read(Requests.Asker, RequestMessages.Payload(Escalating()), clock);

        UpdatePayload update = UpdateMessages.Read(UpdateMessages.Payload(asker, 4));
        DecisionRequest applied = update.ApplyTo(copy, clock);

        Assert.Equal(Requests.Start.AddHours(1), update.EscalatedAt);
        Assert.True(update.DecidedByAsker);
        Assert.Equal(RequestStatus.Decided, applied.Status);
        Assert.Equal(Requests.Start.AddHours(1), applied.EscalatedAt);
        Assert.True(applied.DecidedByAsker);
        Assert.Equal("b", applied.DecidedOption!.Id);
    }

    // Job 708 AC-4: an update without either new property, or with another one, is refused.
    [Theory]
    [InlineData(",\"escalatedAt\":null", "")]
    [InlineData(",\"decidedByAsker\":false", "")]
    [InlineData("\"decidedByAsker\":false", "\"decidedByAsker\":\"false\"")]
    [InlineData("\"decidedByAsker\":false", "\"decidedByAsker\":false,\"reminded\":null")]
    public void Update_DeadlineState_Refused(string valid, string broken)
    {
        DecisionRequest open = Requests.Open(clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve]);
        string json = Encoding.UTF8.GetString(UpdateMessages.Payload(open, 2));
        Assert.Contains(valid, json, StringComparison.Ordinal);
        byte[] payload = Encoding.UTF8.GetBytes(ReplaceFirst(json, valid, broken));

        Refused(UpdateMessages.Error, () => UpdateMessages.Read(payload));
    }

    // Job 708 AC-4: a forged update cannot claim an asker decision on a request that was not escalated.
    [Fact]
    public void Update_DecidedByAskerWithoutEscalation_Refused()
    {
        DecisionRequest asker = AskerDecided();
        DecisionRequest copy = RequestMessages.Read(Requests.Asker, RequestMessages.Payload(Escalating()), clock);
        string json = Encoding.UTF8.GetString(UpdateMessages.Payload(asker, 4));
        int at = json.IndexOf("\"escalatedAt\":\"", StringComparison.Ordinal);
        int end = json.IndexOf('"', at + "\"escalatedAt\":\"".Length) + 1;
        json = json[..at] + "\"escalatedAt\":null" + json[end..];
        UpdatePayload update = UpdateMessages.Read(Encoding.UTF8.GetBytes(json));

        DecisionException error = Assert.Throws<DecisionException>(() => update.ApplyTo(copy, clock));

        Assert.Equal("The request record is not valid.", error.Message);
    }

    // Job 708: the reminder payload is {"requestId"} and nothing else.
    [Fact]
    public void Reminder_RoundTripsAndRefuses()
    {
        Assert.Equal("request-1", ReminderMessages.Read(ReminderMessages.Payload("request-1")).RequestId);

        foreach (string bad in new[]
        {
            "{\"requestId\":\"r\",\"text\":\"hurry\"}",
            "{}",
            "{\"requestId\":\"r r\"}",
            "{\"requestId\":\"r\",\"requestId\":\"r\"}",
            "[]",
        })
        {
            Refused(ReminderMessages.Error, () => ReminderMessages.Read(Encoding.UTF8.GetBytes(bad)));
        }
    }

    [Fact]
    public void Record_Refused_FixedText()
    {
        RequestRecord record = Requests.InStatus(clock, RequestStatus.Decided).ToRecord();
        string json = Encoding.UTF8.GetString(RequestRecords.ToBytes(record));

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
            Refused(RequestRecords.Error, () => RequestRecords.FromBytes(bytes));
        }
    }

    // Job 711: a record carries its Context source ("contextSource": {"note","question"} or null) through the
    // bytes and FromRecord; a bad source is refused; the request payload to peers never holds it.
    [Theory]
    [InlineData(RequestStatus.Draft)]
    [InlineData(RequestStatus.Open)]
    public void Record_ContextSource_RoundTrips(RequestStatus status)
    {
        DecisionRequest request = new("r1", Requests.Asker, clock);
        request.SetQuestion("Which database?");
        request.SetContextSource(new ContextSource("Projects/Queue.md", "q-12"));
        request.SetOptions([new DecisionOption("a", "SQLite", [], []), new DecisionOption("b", "Postgres", [], [])]);
        request.SetDeciders([Requests.Ann]);
        if (status == RequestStatus.Open)
        {
            request.Open(Requests.Start);
        }

        RequestRecord record = request.ToRecord();
        string json = Encoding.UTF8.GetString(RequestRecords.ToBytes(record));
        RequestRecord reread = RequestRecords.FromBytes(RequestRecords.ToBytes(record));
        DecisionRequest back = DecisionRequest.FromRecord(reread, clock);

        Assert.Contains("\"contextSource\":{\"note\":\"Projects/Queue.md\",\"question\":\"q-12\"}", json,
            StringComparison.Ordinal);
        Assert.Equal("Projects/Queue.md", back.ContextSource?.Note);
        Assert.Equal("q-12", back.ContextSource?.QuestionKey);
        Assert.Equal(RequestRecords.ToBytes(record), RequestRecords.ToBytes(back.ToRecord()));
        if (status == RequestStatus.Open)
        {
            string payload = Encoding.UTF8.GetString(RequestMessages.Payload(back));
            Assert.DoesNotContain("contextSource", payload, StringComparison.Ordinal);
            Assert.DoesNotContain("Projects/Queue.md", payload, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Record_WithoutSource_WritesNull_AndBadSourceRefused()
    {
        RequestRecord record = Requests.InStatus(clock, RequestStatus.Open).ToRecord();
        string json = Encoding.UTF8.GetString(RequestRecords.ToBytes(record));
        Assert.Contains("\"contextSource\":null", json, StringComparison.Ordinal);
        Assert.Null(RequestRecords.FromBytes(Encoding.UTF8.GetBytes(json)).ContextSource);

        foreach (string broken in new[]
        {
            "\"contextSource\":{\"note\":\"a.md\"}",
            "\"contextSource\":{\"note\":\"a.md\",\"question\":\"q 1\"}",
            "\"contextSource\":{\"note\":\"\",\"question\":\"q1\"}",
            "\"contextSource\":{\"note\":\"a.md\",\"question\":\"q1\",\"x\":1}",
            "\"contextSource\":\"a.md\"",
        })
        {
            byte[] bytes = Encoding.UTF8.GetBytes(ReplaceFirst(json, "\"contextSource\":null", broken));
            Refused(RequestRecords.Error, () => RequestRecords.FromBytes(bytes));
        }

        byte[] withoutSource = Encoding.UTF8.GetBytes(ReplaceFirst(json, ",\"contextSource\":null", ""));
        Refused(RequestRecords.Error, () => RequestRecords.FromBytes(withoutSource));
    }

    private DecisionRequest Escalating()
    {
        return Requests.Open(
            clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve], Requests.Start.AddHours(1),
            DeadlineOutcome.Escalate);
    }

    private DecisionRequest AskerDecided()
    {
        DecisionRequest request = Escalating();
        request.CheckDeadline(Requests.Start.AddHours(1));
        request.DecideAsAsker(Requests.Asker, "b");
        return request;
    }

    /// <summary>The update's "deadline" property as the writer gives it (a JSON-escaped round-trip time).</summary>
    private static string DeadlineJson(DateTimeOffset deadline)
    {
        return "\"deadline\":" + JsonSerializer.Serialize(deadline.ToString("O", CultureInfo.InvariantCulture));
    }

    /// <summary>Job 826: the asker's open majority request (Ann, Bob, Cid; Eve consulted) and a participant's copy of
    /// it.</summary>
    private (DecisionRequest Asker, DecisionRequest Copy) SuggestionPair()
    {
        DecisionRequest asker = Requests.Open(
            clock, DecisionRule.Majority, [Requests.Ann, Requests.Bob, Requests.Cid], [Requests.Eve]);
        DecisionRequest copy = RequestMessages.Read(Requests.Asker, RequestMessages.Payload(asker), clock);
        return (asker, copy);
    }

    private static string[] NamesOf(byte[] payload)
    {
        using JsonDocument document = JsonDocument.Parse(payload);
        return [.. document.RootElement.EnumerateObject().Select(property => property.Name)];
    }

    // Job 826 AC-9: before any accept the asker writes the current update shape, even with a pending or rejected
    // suggestion, and a current-shape update keeps the copy's options and recommendation.
    [Fact]
    public void Update_BeforeAnAccept_CurrentShapeKeepsTheCopysOptions()
    {
        (DecisionRequest asker, DecisionRequest copy) = SuggestionPair();
        asker.Suggest(Requests.Bob, "s1", new SuggestionEdit(SuggestionChange.AddPro, "a", null, null, "x"), null);
        asker.Suggest(Requests.Eve, "s2", new SuggestionEdit(SuggestionChange.AddPro, "b", null, null, "y"), null);
        asker.RejectSuggestion(Requests.Asker, "s2", null);

        byte[] payload = UpdateMessages.Payload(asker, 2);
        UpdatePayload update = UpdateMessages.Read(payload);
        DecisionRequest applied = update.ApplyTo(copy, clock);

        Assert.DoesNotContain("options", NamesOf(payload));
        Assert.Equal(12, NamesOf(payload).Length);
        Assert.Null(update.Options);
        Assert.Equal(
            copy.Options.Select(option => option.Id + option.Title + string.Join(",", option.Pros)),
            applied.Options.Select(option => option.Id + option.Title + string.Join(",", option.Pros)));
        Assert.Equal("a", applied.Recommendation);
        Assert.Null(applied.ArgumentsChangedAt);
    }

    // Job 826 AC-7, AC-9: once a suggestion was accepted the update carries options, recommendation and
    // argumentsChangedAt; an option change applies as a new round with the verdicts cleared, a pro change in the
    // same round keeps the copy's answered verdicts and sets argumentsChangedAt.
    [Fact]
    public void Update_AfterAnAccept_NewShapeCarriesTheOptions()
    {
        (DecisionRequest asker, DecisionRequest copy) = SuggestionPair();
        asker.Suggest(
            Requests.Bob, "s1", new SuggestionEdit(SuggestionChange.ChangePro, "b", 0, "cheap", "free"), null);
        clock.Advance(TimeSpan.FromMinutes(10));
        asker.AcceptSuggestion(Requests.Asker, "s1");

        byte[] payload = UpdateMessages.Payload(asker, 2);
        Assert.Equal(["options", "recommendation", "argumentsChangedAt"], NamesOf(payload)[^3..]);
        DecisionRequest applied = UpdateMessages.Read(payload).ApplyTo(copy, clock);
        Assert.Equal(["free"], applied.Options[1].Pros);
        Assert.Equal(1, applied.Round);
        Assert.Equal(Requests.Start.AddMinutes(10), applied.ArgumentsChangedAt);

        asker.Suggest(
            Requests.Eve, "s2", new SuggestionEdit(SuggestionChange.DropOption, "a", null, "Option A", null), null);
        asker.AcceptSuggestion(Requests.Asker, "s2");
        DecisionRequest second = UpdateMessages.Read(UpdateMessages.Payload(asker, 3)).ApplyTo(applied, clock);

        Assert.Equal(["b", "c"], second.Options.Select(option => option.Id));
        Assert.Null(second.Recommendation);
        Assert.Equal(2, second.Round);
        Assert.Empty(second.PastRounds);
        Assert.Null(second.ArgumentsChangedAt);
    }

    // Job 826 AC-9: an update in the copy's round whose option ids differ from the copy's is refused.
    [Fact]
    public void Update_SameRoundOtherOptionIds_Refused()
    {
        (DecisionRequest asker, DecisionRequest copy) = SuggestionPair();
        asker.Suggest(Requests.Bob, "s1", new SuggestionEdit(SuggestionChange.AddCon, "c", null, null, "new"), null);
        asker.AcceptSuggestion(Requests.Asker, "s1");
        string json = Encoding.UTF8.GetString(UpdateMessages.Payload(asker, 2));
        Assert.Contains("\"id\":\"c\"", json, StringComparison.Ordinal);
        byte[] payload = Encoding.UTF8.GetBytes(
            json.Replace("\"id\":\"c\"", "\"id\":\"o9\"", StringComparison.Ordinal));
        UpdatePayload update = UpdateMessages.Read(payload);
        byte[] before = RequestRecords.ToBytes(copy.ToRecord());

        DecisionException error = Assert.Throws<DecisionException>(() => update.ApplyTo(copy, clock));

        Assert.Equal("The update changes the options without a new round.", error.Message);
        Assert.Equal(before, RequestRecords.ToBytes(copy.ToRecord()));
    }

    // Job 826 AC-9: the new shape is read strictly: a missing or extra field of it is refused.
    [Theory]
    [InlineData(",\"recommendation\":\"a\"", "")]
    [InlineData(",\"argumentsChangedAt\":", ",\"argumentsChangedAt\":1,\"x\":")]
    public void Update_NewShapeBroken_Refused(string valid, string broken)
    {
        (DecisionRequest asker, _) = SuggestionPair();
        asker.Suggest(Requests.Bob, "s1", new SuggestionEdit(SuggestionChange.AddCon, "c", null, null, "new"), null);
        asker.AcceptSuggestion(Requests.Asker, "s1");
        string json = Encoding.UTF8.GetString(UpdateMessages.Payload(asker, 2));
        Assert.Contains(valid, json, StringComparison.Ordinal);

        Refused(UpdateMessages.Error, () => UpdateMessages.Read(
            Encoding.UTF8.GetBytes(json.Replace(valid, broken, StringComparison.Ordinal))));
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
}
