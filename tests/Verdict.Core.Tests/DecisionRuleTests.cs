namespace Verdict.Core.Tests;

/// <summary>
/// AC-8 to AC-11: each decision rule over sequences of verdicts ("ann:a bob:b" = Ann picks a, then Bob b).
/// </summary>
public sealed class DecisionRuleTests
{
    private static readonly ParticipantId[] Three = [Requests.Ann, Requests.Bob, Requests.Cid];
    private static readonly ParticipantId[] Four = [Requests.Ann, Requests.Bob, Requests.Cid, Requests.Dee];

    [Theory]
    [InlineData("a")]
    [InlineData("b")]
    [InlineData("c")]
    public void SingleOwnerVerdictDecidesAtOnce(string optionId)
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Open(clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve]);

        request.GiveVerdict(Requests.Ann, optionId);

        Assert.Equal(RequestStatus.Decided, request.Status);
        Assert.Equal(optionId, request.DecidedOption?.Id);
        Assert.Equal(Requests.Start, request.DecidedAt);
    }

    [Theory]
    [InlineData("ann:a", null)]
    [InlineData("ann:a bob:a", null)]
    [InlineData("ann:a bob:a cid:b", null)]
    [InlineData("ann:a bob:a cid:a", "a")]
    [InlineData("ann:b bob:a cid:a", null)]
    [InlineData("ann:b bob:a cid:a ann:a", "a")]
    [InlineData("cid:c bob:c ann:c", "c")]
    public void AllAgreeDecidesOnlyWhenEveryDeciderNamesTheSameOption(string verdicts, string? decided)
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Open(clock, DecisionRule.AllAgree, Three, []);

        Give(request, verdicts);

        AssertOutcome(request, decided);
    }

    [Theory]
    [InlineData(3, "ann:a", null)]
    [InlineData(3, "ann:a bob:b", null)]
    [InlineData(3, "ann:a bob:a", "a")]
    [InlineData(3, "ann:a bob:b cid:b", "b")]
    [InlineData(3, "ann:a bob:b cid:c", null)]
    [InlineData(3, "ann:a bob:b ann:b", "b")]
    [InlineData(4, "ann:a bob:a", null)]
    [InlineData(4, "ann:a bob:a cid:b dee:b", null)]
    [InlineData(4, "ann:a bob:a cid:a", "a")]
    [InlineData(4, "ann:a bob:a cid:b cid:a", "a")]
    [InlineData(4, "ann:a bob:a cid:b dee:c bob:b", null)]
    public void MajorityDecidesWhenOneOptionHasMoreThanHalfOfAllDeciders(int count, string verdicts, string? decided)
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Open(clock, DecisionRule.Majority, count == 3 ? Three : Four, []);

        Give(request, verdicts);

        AssertOutcome(request, decided);
    }

    [Fact]
    public void ConsultThenOwnerRefusesOwnerWhileAConsultedPersonHasNotCommented()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Open(
            clock, DecisionRule.ConsultThenOwner, [Requests.Ann], [Requests.Eve, Requests.Fay],
            Requests.Start.AddDays(1));
        request.AddComment(Requests.Eve, "go with a");
        request.AddComment(Requests.Ann, "the owner's own comment does not count");
        request.AddComment(Requests.Asker, "nor does the asker's");

        DecisionException error = Requests.Refused(request, r => r.GiveVerdict(Requests.Ann, "a"));

        Assert.Equal(
            "The owner can decide only after every consulted person has commented or the deadline has passed.",
            error.Message);
        Assert.Empty(request.Verdicts);
        Assert.Equal(RequestStatus.Open, request.Status);
    }

    [Fact]
    public void ConsultThenOwnerDecidesOnceEveryConsultedPersonHasCommented()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Open(
            clock, DecisionRule.ConsultThenOwner, [Requests.Ann], [Requests.Eve, Requests.Fay]);
        request.AddComment(Requests.Eve, "go with a");
        request.AddComment(Requests.Fay, "b looks safer");
        clock.Advance(TimeSpan.FromHours(2));

        request.GiveVerdict(Requests.Ann, "b", "safer");

        Assert.Equal(RequestStatus.Decided, request.Status);
        Assert.Equal("b", request.DecidedOption?.Id);
        Assert.Equal(Requests.Start.AddHours(2), request.DecidedAt);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(59, false)]
    [InlineData(60, true)]
    [InlineData(61, true)]
    public void ConsultThenOwnerAcceptsOwnerOncePassedDeadlineWithoutCheckDeadline(int minutes, bool accepted)
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Open(
            clock, DecisionRule.ConsultThenOwner, [Requests.Ann], [Requests.Eve], Requests.Start.AddMinutes(60));
        clock.Advance(TimeSpan.FromMinutes(minutes));

        if (accepted)
        {
            request.GiveVerdict(Requests.Ann, "c");
            Assert.Equal(RequestStatus.Decided, request.Status);
            Assert.Equal("c", request.DecidedOption?.Id);
            Assert.Equal(Requests.Start.AddMinutes(minutes), request.DecidedAt);
        }
        else
        {
            Requests.Refused(request, r => r.GiveVerdict(Requests.Ann, "c"));
            Assert.Equal(RequestStatus.Open, request.Status);
        }
    }

    private static void Give(DecisionRequest request, string verdicts)
    {
        foreach (string pair in verdicts.Split(' '))
        {
            string[] parts = pair.Split(':');
            Assert.Equal(RequestStatus.Open, request.Status);
            request.GiveVerdict(new ParticipantId(parts[0]), parts[1]);
        }
    }

    private static void AssertOutcome(DecisionRequest request, string? decided)
    {
        if (decided is null)
        {
            Assert.Equal(RequestStatus.Open, request.Status);
            Assert.Null(request.DecidedOption);
        }
        else
        {
            Assert.Equal(RequestStatus.Decided, request.Status);
            Assert.Equal(decided, request.DecidedOption?.Id);
            Assert.Equal(Requests.Start, request.DecidedAt);
        }
    }
}
