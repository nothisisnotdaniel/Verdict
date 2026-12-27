namespace Verdict.Core.Tests;

/// <summary>
/// AC-5: withdraw from Draft or Open; closed requests refuse every action; Draft refuses open-only actions.
/// </summary>
public sealed class LifecycleTests
{
    public static TheoryData<RequestStatus, string> ClosedActions()
    {
        TheoryData<RequestStatus, string> rows = new();
        RequestStatus[] closed = [RequestStatus.Decided, RequestStatus.Undecided, RequestStatus.Withdrawn];
        foreach (RequestStatus status in closed)
        {
            foreach (string action in new[] { "open", "withdraw", "comment", "verdict", "deadline", "edit" })
            {
                rows.Add(status, action);
            }
        }

        return rows;
    }

    [Theory]
    [InlineData(RequestStatus.Draft)]
    [InlineData(RequestStatus.Open)]
    public void WithdrawMovesDraftOrOpenToWithdrawn(RequestStatus status)
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.InStatus(clock, status);

        request.Withdraw();

        Assert.Equal(RequestStatus.Withdrawn, request.Status);
        Assert.Null(request.DecidedOption);
        Assert.Null(request.DecidedAt);
    }

    [Theory]
    [MemberData(nameof(ClosedActions))]
    public void ClosedRequestRefusesEveryActionAndChangesNothing(RequestStatus status, string action)
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.InStatus(clock, status);

        Requests.Refused(request, r => Apply(r, action));

        Assert.Equal(status, request.Status);
    }

    [Theory]
    [InlineData("comment")]
    [InlineData("verdict")]
    [InlineData("deadline")]
    public void DraftRefusesCommentVerdictAndDeadlineCheck(string action)
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.InStatus(clock, RequestStatus.Draft);

        DecisionException error = Requests.Refused(request, r => Apply(r, action));

        Assert.Equal("The request is not open.", error.Message);
        Assert.Equal(RequestStatus.Draft, request.Status);
    }

    [Fact]
    public void OpenRequestCannotBeOpenedAgain()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.InStatus(clock, RequestStatus.Open);

        Requests.Refused(request, r => r.Open(Requests.Start));
    }

    private static void Apply(DecisionRequest request, string action)
    {
        switch (action)
        {
            case "open":
                request.Open(Requests.Start);
                break;
            case "withdraw":
                request.Withdraw();
                break;
            case "comment":
                request.AddComment(Requests.Eve, "A comment");
                break;
            case "verdict":
                request.GiveVerdict(Requests.Ann, "a");
                break;
            case "deadline":
                request.CheckDeadline(Requests.Start.AddDays(30));
                break;
            case "edit":
                request.SetQuestion("Changed?");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action));
        }
    }
}
