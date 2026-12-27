using System.Text;

namespace Verdict.Core.Tests;

/// <summary>Builds requests on a fixed fake clock and snapshots their whole state for "unchanged" checks.</summary>
internal static class Requests
{
    public static readonly DateTimeOffset Start = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

    public static readonly ParticipantId Asker = new("asker");
    public static readonly ParticipantId Ann = new("ann");
    public static readonly ParticipantId Bob = new("bob");
    public static readonly ParticipantId Cid = new("cid");
    public static readonly ParticipantId Dee = new("dee");
    public static readonly ParticipantId Eve = new("eve");
    public static readonly ParticipantId Fay = new("fay");
    public static readonly ParticipantId Stranger = new("stranger");

    public static DecisionOption OptionA => new("a", "Option A", ["fast"], ["costly"]);

    public static DecisionOption OptionB => new("b", "Option B", ["cheap"], ["slow"]);

    public static DecisionOption OptionC => new("c", "Option C", [], []);

    /// <summary>A draft that opens as it is: single owner Ann, consulted Eve, options a, b and c.</summary>
    public static DecisionRequest Draft(FakeTimeProvider clock)
    {
        DecisionRequest request = new("request-1", Asker, clock);
        request.SetQuestion("Which database?");
        request.SetContext("We need one by Q1.");
        request.SetOptions([OptionA, OptionB, OptionC]);
        request.SetRecommendation("a");
        request.SetDeciders([Ann]);
        request.SetConsulted([Eve]);
        request.SetRule(DecisionRule.SingleOwner);
        return request;
    }

    public static DecisionRequest Open(
        FakeTimeProvider clock,
        DecisionRule rule,
        ParticipantId[] deciders,
        ParticipantId[] consulted,
        DateTimeOffset? deadline = null,
        DeadlineOutcome outcome = DeadlineOutcome.CloseUndecided)
    {
        DecisionRequest request = Draft(clock);
        request.SetRule(rule);
        request.SetDeciders(deciders);
        request.SetConsulted(consulted);
        request.SetDeadline(deadline);
        request.SetDeadlineOutcome(outcome);
        request.Open(clock.GetUtcNow());
        return request;
    }

    /// <summary>
    /// The request in the given status: Draft, Open (single owner Ann), or one of the three closed ones.
    /// </summary>
    public static DecisionRequest InStatus(FakeTimeProvider clock, RequestStatus status)
    {
        DecisionRequest request = Draft(clock);
        request.SetDeadline(Start.AddHours(1));
        if (status == RequestStatus.Draft)
        {
            return request;
        }

        request.Open(Start);
        switch (status)
        {
            case RequestStatus.Open:
                break;
            case RequestStatus.Decided:
                request.GiveVerdict(Ann, "b", "cheaper");
                break;
            case RequestStatus.Undecided:
                request.CheckDeadline(Start.AddHours(1));
                break;
            case RequestStatus.Withdrawn:
                request.Withdraw();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(status));
        }

        Assert.Equal(status, request.Status);
        return request;
    }

    /// <summary>
    /// Every visible part of the request as text, so two snapshots are equal only when nothing changed.
    /// </summary>
    public static string Snapshot(DecisionRequest request)
    {
        StringBuilder text = new();
        text.AppendLine($"id={request.Id} asker={request.Asker} status={request.Status}");
        text.AppendLine($"question={request.Question} context={request.Context}");
        foreach (DecisionOption option in request.Options)
        {
            text.AppendLine(
                $"option={option.Id}|{option.Title}|{string.Join(",", option.Pros)}|{string.Join(",", option.Cons)}");
        }

        text.AppendLine($"recommendation={request.Recommendation}");
        text.AppendLine($"deciders={string.Join(",", request.Deciders)}");
        text.AppendLine($"consulted={string.Join(",", request.Consulted)}");
        text.AppendLine($"rule={request.Rule} deadline={request.Deadline:O} outcome={request.DeadlineOutcome}");
        foreach (Comment comment in request.Comments)
        {
            text.AppendLine($"comment={comment.Author}|{comment.At:O}|{comment.Text}");
        }

        foreach (Verdict verdict in request.Verdicts)
        {
            text.AppendLine($"verdict={verdict.Decider}|{verdict.OptionId}|{verdict.At:O}|{verdict.Reason}");
        }

        text.AppendLine($"decided={request.DecidedOption?.Id} at={request.DecidedAt:O}");
        text.AppendLine($"escalated={request.EscalatedAt:O} byAsker={request.DecidedByAsker}");
        text.AppendLine($"source={request.ContextSource?.Note}|{request.ContextSource?.QuestionKey}");
        text.AppendLine(
            $"round={request.Round} supersedes={request.Supersedes?.RequestId}@{request.Supersedes?.Round}");
        foreach (DecisionRound past in request.PastRounds)
        {
            text.Append($"past={past.Round}|{past.DecidedOptionId}|{past.DecidedAt:O}");
            foreach (Verdict verdict in past.Verdicts)
            {
                text.Append($"|{verdict.Decider}:{verdict.OptionId}:{verdict.At:O}:{verdict.Reason}");
            }

            text.AppendLine();
        }

        return text.ToString();
    }

    /// <summary>A copy of <paramref name="record"/> with the given status, decision and deadline state.</summary>
    public static RequestRecord Copy(
        RequestRecord record,
        RequestStatus status,
        string? decidedOption,
        DateTimeOffset? decidedAt,
        DateTimeOffset? escalatedAt,
        bool decidedByAsker)
    {
        return new RequestRecord
        {
            Id = record.Id,
            Asker = record.Asker,
            Status = status,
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
            DecidedAt = decidedAt,
            EscalatedAt = escalatedAt,
            DecidedByAsker = decidedByAsker,
            ContextSource = record.ContextSource,
        };
    }

    /// <summary>Runs an action that must be refused and checks that it left the request unchanged.</summary>
    public static DecisionException Refused(DecisionRequest request, Action<DecisionRequest> action)
    {
        string before = Snapshot(request);
        DecisionException error = Assert.Throws<DecisionException>(() => action(request));
        Assert.Equal(before, Snapshot(request));
        return error;
    }
}
