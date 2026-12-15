namespace Verdict.Core.Tests;

/// <summary>AC-4: Open moves a valid draft to Open; each failed condition throws naming it and keeps Draft.</summary>
public sealed class OpenValidationTests
{
    public static TheoryData<string, string> Failures => new()
    {
        { "blank question", "The question is blank." },
        { "one option", "A request needs at least two options." },
        { "no options", "A request needs at least two options." },
        { "blank title", "Every option needs a title." },
        { "duplicate title", "Option titles must be unique." },
        { "unknown recommendation", "The recommendation is not one of the options." },
        { "no decider", "A request needs at least one decider." },
        { "duplicate decider", "Deciders must be unique." },
        { "decider also consulted", "No one can be both decider and consulted." },
        { "single owner with two deciders", "This rule needs exactly one decider." },
        { "consult then owner with two deciders", "This rule needs exactly one decider." },
        { "consult then owner without consulted", "Consult-then-owner needs at least one consulted person." },
        { "deadline now", "The deadline must be in the future." },
        { "deadline past", "The deadline must be in the future." },
    };

    [Fact]
    public void ValidDraftOpens()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Draft(clock);
        request.SetDeadline(Requests.Start.AddTicks(1));

        request.Open(Requests.Start);

        Assert.Equal(RequestStatus.Open, request.Status);
    }

    [Theory]
    [InlineData(DecisionRule.SingleOwner)]
    [InlineData(DecisionRule.AllAgree)]
    [InlineData(DecisionRule.Majority)]
    [InlineData(DecisionRule.ConsultThenOwner)]
    public void EachRuleOpensWithoutRecommendationOrDeadline(DecisionRule rule)
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Draft(clock);
        request.SetRecommendation(null);
        request.SetRule(rule);
        if (rule == DecisionRule.AllAgree || rule == DecisionRule.Majority)
        {
            request.SetDeciders([Requests.Ann, Requests.Bob, Requests.Cid]);
            request.SetConsulted([]);
        }

        request.Open(Requests.Start);

        Assert.Equal(RequestStatus.Open, request.Status);
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public void FailedConditionIsNamedAndRequestStaysDraft(string condition, string message)
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Draft(clock);
        Break(request, condition);

        DecisionException error = Requests.Refused(request, r => r.Open(Requests.Start));

        Assert.Equal(message, error.Message);
        Assert.Equal(RequestStatus.Draft, request.Status);
    }

    private static void Break(DecisionRequest request, string condition)
    {
        switch (condition)
        {
            case "blank question":
                request.SetQuestion(" \t\n");
                break;
            case "one option":
                request.SetOptions([Requests.OptionA]);
                break;
            case "no options":
                request.SetOptions([]);
                break;
            case "blank title":
                request.SetOptions([Requests.OptionA, new DecisionOption("x", "  ", [], [])]);
                break;
            case "duplicate title":
                request.SetOptions([Requests.OptionA, new DecisionOption("x", " option a ", [], [])]);
                break;
            case "unknown recommendation":
                request.SetRecommendation("zzz");
                break;
            case "no decider":
                request.SetDeciders([]);
                break;
            case "duplicate decider":
                request.SetRule(DecisionRule.Majority);
                request.SetDeciders([Requests.Ann, new ParticipantId("ann")]);
                break;
            case "decider also consulted":
                request.SetConsulted([Requests.Eve, Requests.Ann]);
                break;
            case "single owner with two deciders":
                request.SetDeciders([Requests.Ann, Requests.Bob]);
                break;
            case "consult then owner with two deciders":
                request.SetRule(DecisionRule.ConsultThenOwner);
                request.SetDeciders([Requests.Ann, Requests.Bob]);
                break;
            case "consult then owner without consulted":
                request.SetRule(DecisionRule.ConsultThenOwner);
                request.SetConsulted([]);
                break;
            case "deadline now":
                request.SetDeadline(Requests.Start);
                break;
            case "deadline past":
                request.SetDeadline(Requests.Start.AddMinutes(-1));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(condition));
        }
    }
}
