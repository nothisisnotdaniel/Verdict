using System.Reflection;

namespace Verdict.Core.Tests;

/// <summary>AC-3: a new request is a draft with a fixed asker; edits work only in Draft.</summary>
public sealed class DraftEditTests
{
    public static TheoryData<string> Edits => new()
    {
        "question", "context", "options", "recommendation", "deciders", "consulted", "rule", "deadline", "outcome",
        "context source",
    };

    public static TheoryData<RequestStatus, string> ClosedEdits()
    {
        TheoryData<RequestStatus, string> rows = new();
        foreach (RequestStatus status in new[]
        {
            RequestStatus.Open, RequestStatus.Decided, RequestStatus.Undecided, RequestStatus.Withdrawn,
        })
        {
            foreach (string edit in Edits)
            {
                rows.Add(status, edit);
            }
        }

        return rows;
    }

    [Fact]
    public void NewRequestIsDraftWithTheGivenAskerAndDefaults()
    {
        FakeTimeProvider clock = new(Requests.Start);

        DecisionRequest request = new("request-7", Requests.Asker, clock);

        Assert.Equal(RequestStatus.Draft, request.Status);
        Assert.Equal("request-7", request.Id);
        Assert.Equal(Requests.Asker, request.Asker);
        Assert.Equal("", request.Question);
        Assert.Empty(request.Options);
        Assert.Empty(request.Deciders);
        Assert.Empty(request.Comments);
        Assert.Empty(request.Verdicts);
        Assert.Null(request.Recommendation);
        Assert.Null(request.Deadline);
        Assert.Null(request.DecidedOption);
        Assert.Null(request.DecidedAt);
    }

    [Fact]
    public void AskerHasNoSetter()
    {
        PropertyInfo? asker = typeof(DecisionRequest).GetProperty(nameof(DecisionRequest.Asker));

        Assert.NotNull(asker);
        Assert.Null(asker.SetMethod);
    }

    [Fact]
    public void DraftTakesEveryEdit()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = new("request-1", Requests.Asker, clock);
        DateTimeOffset deadline = Requests.Start.AddDays(2);

        request.SetQuestion("  Which database? ");
        request.SetContext("line one\nline two");
        request.SetOptions([Requests.OptionA, Requests.OptionB]);
        request.SetRecommendation("b");
        request.SetDeciders([Requests.Ann, Requests.Bob]);
        request.SetConsulted([Requests.Eve]);
        request.SetRule(DecisionRule.Majority);
        request.SetDeadline(deadline);
        request.SetDeadlineOutcome(DeadlineOutcome.Escalate);

        Assert.Equal("  Which database? ", request.Question);
        Assert.Equal("line one\nline two", request.Context);
        Assert.Equal(["a", "b"], request.Options.Select(option => option.Id));
        Assert.Equal("Option A", request.Options[0].Title);
        Assert.Equal(["fast"], request.Options[0].Pros);
        Assert.Equal(["costly"], request.Options[0].Cons);
        Assert.Equal("b", request.Recommendation);
        Assert.Equal([Requests.Ann, Requests.Bob], request.Deciders);
        Assert.Equal([Requests.Eve], request.Consulted);
        Assert.Equal(DecisionRule.Majority, request.Rule);
        Assert.Equal(deadline, request.Deadline);
        Assert.Equal(DeadlineOutcome.Escalate, request.DeadlineOutcome);
        Assert.Equal(RequestStatus.Draft, request.Status);
    }

    [Fact]
    public void DraftSetsAndClearsTheContextSource()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Draft(clock);
        Assert.Null(request.ContextSource);

        request.SetContextSource(new ContextSource("Projects/Queue.md", "q-12"));
        Assert.Equal("Projects/Queue.md", request.ContextSource?.Note);
        Assert.Equal("q-12", request.ContextSource?.QuestionKey);

        request.SetContextSource(null);
        Assert.Null(request.ContextSource);
    }

    [Fact]
    public void DraftEditsCanClearRecommendationAndDeadline()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Draft(clock);
        request.SetDeadline(Requests.Start.AddDays(1));

        request.SetRecommendation(null);
        request.SetDeadline(null);

        Assert.Null(request.Recommendation);
        Assert.Null(request.Deadline);
    }

    [Fact]
    public void DuplicateOptionIdsAreRefused()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Draft(clock);

        Requests.Refused(request, r => r.SetOptions([Requests.OptionA, new DecisionOption("a", "Other", [], [])]));
    }

    [Theory]
    [MemberData(nameof(ClosedEdits))]
    public void EditOutsideDraftIsRefusedAndChangesNothing(RequestStatus status, string edit)
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.InStatus(clock, status);

        DecisionException error = Requests.Refused(request, r => Apply(r, edit));

        Assert.Equal("The request can be changed only while it is a draft.", error.Message);
    }

    private static void Apply(DecisionRequest request, string edit)
    {
        switch (edit)
        {
            case "question":
                request.SetQuestion("Another question?");
                break;
            case "context":
                request.SetContext("Other context");
                break;
            case "options":
                request.SetOptions([Requests.OptionB, Requests.OptionC]);
                break;
            case "recommendation":
                request.SetRecommendation("c");
                break;
            case "deciders":
                request.SetDeciders([Requests.Bob]);
                break;
            case "consulted":
                request.SetConsulted([Requests.Fay]);
                break;
            case "rule":
                request.SetRule(DecisionRule.AllAgree);
                break;
            case "deadline":
                request.SetDeadline(Requests.Start.AddDays(9));
                break;
            case "outcome":
                request.SetDeadlineOutcome(DeadlineOutcome.Escalate);
                break;
            case "context source":
                request.SetContextSource(new ContextSource("Notes/Other.md", "q-2"));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(edit));
        }
    }
}
