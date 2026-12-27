using System.Text.Json;
using Verdict.Core.Identity;

namespace Verdict.Core.Messages;

/// <summary>The asker's state of a request, sent to every participant after each change (kind <c>update</c>,
/// docs/messages.md): UTF-8 JSON <c>{"requestId","revision","status","decidedOption","decidedAt",
/// "comments":[{"author","at","text"}],"answered":[ids],"escalatedAt","decidedByAsker","round","deadline",
/// "pastRounds":[{"round","decidedOption","decidedAt"}]}</c>. <c>answered</c> names the deciders who gave a verdict,
/// never their options; past rounds carry no verdicts either. Once a suggestion of the request was accepted (job 826)
/// the asker writes a second shape that adds <c>"options":[{"id","title","pros","cons"}]</c>, <c>"recommendation"</c>
/// and <c>"argumentsChangedAt"</c>; both shapes are read. Participants keep only an update whose revision is above
/// the one they hold.</summary>
public static class UpdateMessages
{
    public const string Kind = "update";

    public const string Error = "The update payload is not valid.";

    private static readonly string[] Names =
    [
        "requestId", "revision", "status", "decidedOption", "decidedAt", "comments", "answered", "escalatedAt",
        "decidedByAsker", "round", "deadline", "pastRounds",
    ];

    private static readonly string[] OptionNames = [.. Names, "options", "recommendation", "argumentsChangedAt"];

    public static byte[] Payload(DecisionRequest request, long revision)
    {
        ArgumentNullException.ThrowIfNull(request);
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("requestId", request.Id);
            writer.WriteNumber("revision", revision);
            writer.WriteString("status", request.Status.ToString());
            StrictJson.WriteStringOrNull(writer, "decidedOption", request.DecidedOption?.Id);
            StrictJson.WriteTime(writer, "decidedAt", request.DecidedAt);
            RequestRecords.WriteComments(writer, request.Comments);
            StrictJson.WriteStrings(writer, "answered", request.Verdicts.Select(verdict => verdict.Decider.Value));
            StrictJson.WriteTime(writer, "escalatedAt", request.EscalatedAt);
            writer.WriteBoolean("decidedByAsker", request.DecidedByAsker);
            writer.WriteNumber("round", request.Round);
            StrictJson.WriteTime(writer, "deadline", request.Deadline);
            writer.WriteStartArray("pastRounds");
            foreach (DecisionRound past in request.PastRounds)
            {
                writer.WriteStartObject();
                writer.WriteNumber("round", past.Round);
                writer.WriteString("decidedOption", past.DecidedOptionId);
                StrictJson.WriteTime(writer, "decidedAt", past.DecidedAt);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            if (request.Suggestions.Any(suggestion => suggestion.Status == SuggestionStatus.Accepted))
            {
                RequestRecords.WriteOptions(writer, request.Options);
                StrictJson.WriteStringOrNull(writer, "recommendation", request.Recommendation);
                StrictJson.WriteTime(writer, "argumentsChangedAt", request.ArgumentsChangedAt);
            }

            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>Reads an update payload of either shape; any other shape, a revision or round below 1, a past round
    /// below 1 or a blank past option, or the status draft throws <see cref="IdentityException"/>
    /// (<see cref="Error"/>).</summary>
    public static UpdatePayload Read(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return StrictJson.Parse(payload, Error, root =>
        {
            bool withOptions = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("options", out _);
            StrictJson json = StrictJson.Object(root, Error, withOptions ? OptionNames : Names);
            long revision = json.Long("revision");
            RequestStatus status = json.Enum<RequestStatus>("status");
            int round = json.Int("round");
            if (revision < 1 || status == RequestStatus.Draft || round < 1)
            {
                throw new IdentityException(Error);
            }

            List<DecisionRound> pastRounds = [];
            foreach (JsonElement item in json.Array("pastRounds"))
            {
                StrictJson past = StrictJson.Object(item, Error, "round", "decidedOption", "decidedAt");
                int number = past.Int("round");
                string option = past.String("decidedOption");
                if (number < 1 || string.IsNullOrWhiteSpace(option))
                {
                    throw new IdentityException(Error);
                }

                pastRounds.Add(new DecisionRound(number, option, past.Time("decidedAt"), []));
            }

            return new UpdatePayload(
                json.Id("requestId"),
                revision,
                status,
                json.StringOrNull("decidedOption"),
                json.TimeOrNull("decidedAt"),
                RequestRecords.ReadComments(json, Error),
                json.Participants("answered"),
                json.TimeOrNull("escalatedAt"),
                json.Bool("decidedByAsker"),
                round,
                json.TimeOrNull("deadline"),
                pastRounds,
                withOptions ? RequestRecords.ReadOptions(json, Error) : null,
                withOptions ? json.StringOrNull("recommendation") : null,
                withOptions ? json.TimeOrNull("argumentsChangedAt") : null);
        });
    }
}

/// <summary>A read update payload.</summary>
public sealed class UpdatePayload
{
    public UpdatePayload(
        string requestId,
        long revision,
        RequestStatus status,
        string? decidedOptionId,
        DateTimeOffset? decidedAt,
        IReadOnlyList<Comment> comments,
        IReadOnlyList<ParticipantId> answered,
        DateTimeOffset? escalatedAt,
        bool decidedByAsker,
        int round,
        DateTimeOffset? deadline,
        IReadOnlyList<DecisionRound> pastRounds,
        IReadOnlyList<DecisionOption>? options = null,
        string? recommendation = null,
        DateTimeOffset? argumentsChangedAt = null)
    {
        RequestId = requestId;
        Revision = revision;
        Status = status;
        DecidedOptionId = decidedOptionId;
        DecidedAt = decidedAt;
        Comments = comments;
        Answered = answered;
        EscalatedAt = escalatedAt;
        DecidedByAsker = decidedByAsker;
        Round = round;
        Deadline = deadline;
        PastRounds = pastRounds;
        Options = options;
        Recommendation = recommendation;
        ArgumentsChangedAt = argumentsChangedAt;
    }

    public string RequestId { get; }

    public long Revision { get; }

    public RequestStatus Status { get; }

    public string? DecidedOptionId { get; }

    public DateTimeOffset? DecidedAt { get; }

    public IReadOnlyList<Comment> Comments { get; }

    /// <summary>The deciders who gave a verdict (ids only).</summary>
    public IReadOnlyList<ParticipantId> Answered { get; }

    /// <summary>When the asker escalated the request at its deadline, or null.</summary>
    public DateTimeOffset? EscalatedAt { get; }

    /// <summary>True when the asker decided the escalated request.</summary>
    public bool DecidedByAsker { get; }

    /// <summary>The asker's current decision round.</summary>
    public int Round { get; }

    /// <summary>The asker's deadline for the current round (a reopen may change it), or null.</summary>
    public DateTimeOffset? Deadline { get; }

    /// <summary>The earlier rounds: number, decided option and time, no verdicts.</summary>
    public IReadOnlyList<DecisionRound> PastRounds { get; }

    /// <summary>The asker's options (the second shape, job 826), or null for the first shape.</summary>
    public IReadOnlyList<DecisionOption>? Options { get; }

    /// <summary>The asker's recommended option (second shape only).</summary>
    public string? Recommendation { get; }

    /// <summary>When the asker last accepted a pro or con change in this round (second shape only), or null.</summary>
    public DateTimeOffset? ArgumentsChangedAt { get; }

    /// <summary>The participant's copy <paramref name="local"/> with this update's status, decided option,
    /// escalation, asker decision and comments (and no verdicts: participants do not see options of other
    /// deciders); the second shape also brings the options, recommendation and arguments time, the first keeps the
    /// copy's options. The copy's own suggestions stay. Throws <see cref="DecisionException"/> when the result is not
    /// a valid request (an author who is not a participant, an unknown option, an answered id that is not a decider,
    /// an asker decision without escalation), the ids differ, or an update of the same round changes the option
    /// ids; <paramref name="local"/> is unchanged either way.</summary>
    public DecisionRequest ApplyTo(DecisionRequest local, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(time);
        if (!string.Equals(local.Id, RequestId, StringComparison.Ordinal))
        {
            throw new DecisionException("The update is for another request.");
        }

        if (Answered.Any(id => !local.Deciders.Contains(id)) || Answered.Distinct().Count() != Answered.Count)
        {
            throw new DecisionException("The update names an answer from someone who is not a decider.");
        }

        if (Round < local.Round)
        {
            throw new DecisionException("The update is for an older round.");
        }

        if (Options is not null && Round == local.Round && !SameIds(Options, local.Options))
        {
            throw new DecisionException("The update changes the options without a new round.");
        }

        RequestRecord now = local.ToRecord();
        RequestRecord next = new()
        {
            Id = now.Id,
            Asker = now.Asker,
            Status = Status,
            Question = now.Question,
            Context = now.Context,
            Options = Options ?? now.Options,
            Recommendation = Options is null ? now.Recommendation : Recommendation,
            Deciders = now.Deciders,
            Consulted = now.Consulted,
            Rule = now.Rule,
            Deadline = Deadline,
            DeadlineOutcome = now.DeadlineOutcome,
            Comments = Comments,
            Verdicts = [],
            DecidedOptionId = DecidedOptionId,
            DecidedAt = DecidedAt,
            EscalatedAt = EscalatedAt,
            DecidedByAsker = DecidedByAsker,
            Round = Round,
            PastRounds = PastRounds,
            Supersedes = now.Supersedes,
            Suggestions = now.Suggestions,
            ArgumentsChangedAt = Options is not null ? ArgumentsChangedAt
                : Round == local.Round ? now.ArgumentsChangedAt : null,
        };
        return DecisionRequest.FromRecord(next, time);
    }

    private static bool SameIds(IReadOnlyList<DecisionOption> left, IReadOnlyList<DecisionOption> right)
    {
        return left.Select(option => option.Id).Order(StringComparer.Ordinal)
            .SequenceEqual(right.Select(option => option.Id).Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }
}
