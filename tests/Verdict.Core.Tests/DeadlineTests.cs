namespace Verdict.Core.Tests;

/// <summary>
/// CheckDeadline closes an open request as Undecided only at or after a CloseUndecided deadline (#1 AC-13); job 708:
/// the reminder time (AC-1), escalation (AC-2), the asker's decision (AC-3) and the record checks (AC-4).
/// </summary>
public sealed class DeadlineTests
{
    [Theory]
    [InlineData(-1, DeadlineOutcome.CloseUndecided, RequestStatus.Open)]
    [InlineData(0, DeadlineOutcome.CloseUndecided, RequestStatus.Undecided)]
    [InlineData(1, DeadlineOutcome.CloseUndecided, RequestStatus.Undecided)]
    [InlineData(-1, DeadlineOutcome.Escalate, RequestStatus.Open)]
    [InlineData(0, DeadlineOutcome.Escalate, RequestStatus.Open)]
    [InlineData(1, DeadlineOutcome.Escalate, RequestStatus.Open)]
    public void CheckDeadlineBeforeAtAndAfterTheDeadline(
        int minutesFromDeadline,
        DeadlineOutcome outcome,
        RequestStatus expected)
    {
        FakeTimeProvider clock = new(Requests.Start);
        DateTimeOffset deadline = Requests.Start.AddHours(1);
        DecisionRequest request = Requests.Open(
            clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve], deadline, outcome);

        request.CheckDeadline(deadline.AddMinutes(minutesFromDeadline));

        Assert.Equal(expected, request.Status);
        Assert.Null(request.DecidedOption);
        Assert.Null(request.DecidedAt);
    }

    [Fact]
    public void CheckDeadlineWithoutDeadlineKeepsRequestOpen()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Open(clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve]);

        request.CheckDeadline(Requests.Start.AddYears(10));

        Assert.Equal(RequestStatus.Open, request.Status);
    }

    [Fact]
    public void EscalatedRequestStillTakesVerdictsAfterTheDeadline()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DateTimeOffset deadline = Requests.Start.AddHours(1);
        DecisionRequest request = Requests.Open(
            clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve], deadline, DeadlineOutcome.Escalate);
        request.CheckDeadline(deadline);
        clock.Advance(TimeSpan.FromHours(2));

        request.GiveVerdict(Requests.Ann, "a");

        Assert.Equal(RequestStatus.Decided, request.Status);
    }

    // AC-1: the later of a day before the deadline and halfway there.
    [Theory]
    [InlineData(72, 48)]
    [InlineData(10, 5)]
    [InlineData(48, 24)]
    public void ReminderAt_DayBeforeOrHalfway(int deadlineHours, int expectedHours)
    {
        DateTimeOffset reminder = DeadlineSchedule.ReminderAt(
            Requests.Start, Requests.Start.AddHours(deadlineHours));

        Assert.Equal(Requests.Start.AddHours(expectedHours), reminder);
    }

    // AC-2: an Escalate deadline keeps the request open and stamps EscalatedAt once; before it nothing changes.
    [Fact]
    public void CheckDeadline_Escalate_SetsEscalatedAtOnce()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Escalating(clock);
        DateTimeOffset deadline = request.Deadline!.Value;
        string before = Requests.Snapshot(request);

        request.CheckDeadline(deadline.AddMinutes(-1));
        Assert.Equal(before, Requests.Snapshot(request));

        request.CheckDeadline(deadline.AddMinutes(5));
        request.CheckDeadline(deadline.AddHours(3));

        Assert.Equal(RequestStatus.Open, request.Status);
        Assert.Equal(deadline.AddMinutes(5), request.EscalatedAt);
        Assert.False(request.DecidedByAsker);
    }

    // AC-2: CloseUndecided behaves as before and never escalates.
    [Fact]
    public void CheckDeadline_CloseUndecided_NoEscalation()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DateTimeOffset deadline = Requests.Start.AddHours(1);
        DecisionRequest request = Requests.Open(
            clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve], deadline);

        request.CheckDeadline(deadline);

        Assert.Equal(RequestStatus.Undecided, request.Status);
        Assert.Null(request.EscalatedAt);
    }

    // AC-3: the asker decides an escalated request; the decision time comes from the clock.
    [Fact]
    public void DecideAsAsker_Escalated_Decides()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Escalating(clock);
        request.CheckDeadline(request.Deadline!.Value);
        clock.Advance(TimeSpan.FromHours(5));

        request.DecideAsAsker(Requests.Asker, "b");

        Assert.Equal(RequestStatus.Decided, request.Status);
        Assert.Equal("b", request.DecidedOption!.Id);
        Assert.Equal(Requests.Start.AddHours(5), request.DecidedAt);
        Assert.True(request.DecidedByAsker);
    }

    public static TheoryData<string, string> AskerRefusals => new()
    {
        { "not asker", "Only the asker can decide after escalation." },
        { "not escalated", "The request is not escalated." },
        { "unknown option", "The verdict names an unknown option." },
        { "not open", "The request is not open." },
    };

    // AC-3: every refusal throws its fixed text and leaves the request unchanged.
    [Theory]
    [MemberData(nameof(AskerRefusals))]
    public void DecideAsAsker_Refused_Unchanged(string what, string expected)
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Escalating(clock);
        if (what != "not escalated")
        {
            request.CheckDeadline(request.Deadline!.Value);
        }

        if (what == "not open")
        {
            request.GiveVerdict(Requests.Ann, "a");
        }

        ParticipantId caller = what == "not asker" ? Requests.Ann : Requests.Asker;
        string option = what == "unknown option" ? "zz" : "b";

        DecisionException error = Requests.Refused(request, r => r.DecideAsAsker(caller, option));

        Assert.Equal(expected, error.Message);
    }

    // AC-3: while escalated, deciders' verdicts are still taken and decide by the rule.
    [Fact]
    public void Escalated_VerdictsStillDecideByRule()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Open(
            clock, DecisionRule.Majority, [Requests.Ann, Requests.Bob, Requests.Cid], [],
            Requests.Start.AddHours(1), DeadlineOutcome.Escalate);
        request.CheckDeadline(Requests.Start.AddHours(1));

        request.GiveVerdict(Requests.Ann, "c");
        Assert.Equal(RequestStatus.Open, request.Status);
        request.GiveVerdict(Requests.Bob, "c");

        Assert.Equal(RequestStatus.Decided, request.Status);
        Assert.Equal("c", request.DecidedOption!.Id);
        Assert.False(request.DecidedByAsker);
    }

    // AC-4: the record of an escalated and of an asker-decided request comes back as it was.
    [Fact]
    public void FromRecord_EscalatedAndDecidedByAsker_RoundTrip()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Escalating(clock);
        request.CheckDeadline(request.Deadline!.Value);
        DecisionRequest escalated = DecisionRequest.FromRecord(request.ToRecord(), clock);
        Assert.Equal(Requests.Snapshot(request), Requests.Snapshot(escalated));

        request.DecideAsAsker(Requests.Asker, "a");
        DecisionRequest decided = DecisionRequest.FromRecord(request.ToRecord(), clock);

        Assert.Equal(Requests.Snapshot(request), Requests.Snapshot(decided));
    }

    public static TheoryData<string> BadRecords => new()
    {
        "escalated, close undecided",
        "escalated, no deadline",
        "escalated before deadline",
        "draft escalated",
        "draft decided by asker",
        "decided by asker, open",
        "decided by asker, not escalated",
    };

    // AC-4: FromRecord refuses inconsistent escalation and asker decisions with the fixed text.
    [Theory]
    [MemberData(nameof(BadRecords))]
    public void FromRecord_BadDeadlineState_Refused(string what)
    {
        FakeTimeProvider clock = new(Requests.Start);
        DateTimeOffset deadline = Requests.Start.AddHours(1);
        RequestRecord record = what switch
        {
            "escalated, close undecided" => Copy(
                Requests.Open(clock, DecisionRule.SingleOwner, [Requests.Ann], [], deadline), deadline, false),
            "escalated, no deadline" => Copy(
                Requests.Open(clock, DecisionRule.SingleOwner, [Requests.Ann], [], null, DeadlineOutcome.Escalate),
                deadline,
                false),
            "escalated before deadline" => Copy(Escalating(clock), deadline.AddSeconds(-1), false),
            "draft escalated" => Copy(Requests.Draft(clock), deadline, false),
            "draft decided by asker" => Copy(Requests.Draft(clock), null, true),
            "decided by asker, open" => Copy(Escalating(clock), deadline, true),
            _ => Requests.Copy(
                Escalating(clock).ToRecord(), RequestStatus.Decided, "a", deadline, null, true),
        };

        DecisionException error = Assert.Throws<DecisionException>(() => DecisionRequest.FromRecord(record, clock));

        Assert.Equal("The request record is not valid.", error.Message);
    }

    private static RequestRecord Copy(DecisionRequest request, DateTimeOffset? escalatedAt, bool decidedByAsker)
    {
        RequestRecord record = request.ToRecord();
        return Requests.Copy(
            record, record.Status, record.DecidedOptionId, record.DecidedAt, escalatedAt, decidedByAsker);
    }

    private static DecisionRequest Escalating(FakeTimeProvider clock)
    {
        return Requests.Open(
            clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve], Requests.Start.AddHours(1),
            DeadlineOutcome.Escalate);
    }
}
