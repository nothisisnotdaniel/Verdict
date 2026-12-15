namespace Verdict.Core.Tests;

/// <summary>
/// AC-13: CheckDeadline closes an open request as Undecided only at or after a CloseUndecided deadline.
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
}
