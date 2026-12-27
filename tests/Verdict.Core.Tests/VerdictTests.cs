namespace Verdict.Core.Tests;

/// <summary>
/// AC-7: only a named decider gives a verdict, for an existing option; a later verdict replaces theirs.
/// </summary>
/// <remarks>AC-12: deciding records status, chosen option and decision time.</remarks>
public sealed class VerdictTests
{
    [Fact]
    public void LaterVerdictReplacesTheDecidersEarlierOne()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Open(
            clock, DecisionRule.AllAgree, [Requests.Ann, Requests.Bob, Requests.Cid], []);

        request.GiveVerdict(Requests.Ann, "a", "first thought");
        clock.Advance(TimeSpan.FromHours(1));
        request.GiveVerdict(Requests.Ann, "b", "changed my mind");

        Verdict verdict = Assert.Single(request.Verdicts);
        Assert.Equal(Requests.Ann, verdict.Decider);
        Assert.Equal("b", verdict.OptionId);
        Assert.Equal(Requests.Start.AddHours(1), verdict.At);
        Assert.Equal("changed my mind", verdict.Reason);
        Assert.Equal(RequestStatus.Open, request.Status);
    }

    [Fact]
    public void VerdictWithoutReasonKeepsNullReason()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Open(
            clock, DecisionRule.Majority, [Requests.Ann, Requests.Bob, Requests.Cid], []);

        request.GiveVerdict(Requests.Bob, "c");

        Assert.Null(Assert.Single(request.Verdicts).Reason);
    }

    [Theory]
    [InlineData("asker")]
    [InlineData("eve")]
    [InlineData("stranger")]
    public void VerdictFromSomeoneWhoIsNotADeciderIsRefused(string who)
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Open(clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve]);

        DecisionException error = Requests.Refused(request, r => r.GiveVerdict(new ParticipantId(who), "a"));

        Assert.Equal("Only a decider can give a verdict.", error.Message);
    }

    [Theory]
    [InlineData("zzz")]
    [InlineData("A")]
    [InlineData("")]
    public void VerdictForUnknownOptionIsRefused(string optionId)
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Open(clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve]);

        DecisionException error = Requests.Refused(request, r => r.GiveVerdict(Requests.Ann, optionId));

        Assert.Equal("The verdict names an unknown option.", error.Message);
    }

    [Fact]
    public void DecidingRecordsStatusOptionAndTimeFromTheClock()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Open(
            clock, DecisionRule.Majority, [Requests.Ann, Requests.Bob, Requests.Cid], []);
        clock.Advance(TimeSpan.FromMinutes(10));
        request.GiveVerdict(Requests.Ann, "c");
        clock.Advance(TimeSpan.FromMinutes(20));

        request.GiveVerdict(Requests.Bob, "c");

        Assert.Equal(RequestStatus.Decided, request.Status);
        Assert.NotNull(request.DecidedOption);
        Assert.Equal("c", request.DecidedOption.Id);
        Assert.Equal(Requests.Start.AddMinutes(30), request.DecidedAt);
    }

    [Fact]
    public void OpenRequestHasNoDecision()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Open(clock, DecisionRule.AllAgree, [Requests.Ann, Requests.Bob], []);

        request.GiveVerdict(Requests.Ann, "a");

        Assert.Null(request.DecidedOption);
        Assert.Null(request.DecidedAt);
    }
}
