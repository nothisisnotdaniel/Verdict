using System.Text.Json;
using Verdict.Core.Identity;

namespace Verdict.Core.Messages;

/// <summary>The asker's state of a request, sent to every participant after each change (kind <c>update</c>,
/// docs/messages.md): UTF-8 JSON <c>{"requestId","revision","status","decidedOption","decidedAt",
/// "comments":[{"author","at","text"}],"answered":[ids]}</c>. <c>answered</c> names the deciders who gave a verdict,
/// never their options. Participants keep only an update whose revision is above the one they hold.</summary>
public static class UpdateMessages
{
    public const string Kind = "update";

    public const string Error = "The update payload is not valid.";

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
            DecisionRecords.WriteComments(writer, request.Comments);
            StrictJson.WriteStrings(writer, "answered", request.Verdicts.Select(verdict => verdict.Decider.Value));
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>Reads an update payload; any other shape, a revision below 1 or the status draft throws
    /// <see cref="IdentityException"/> (<see cref="Error"/>).</summary>
    public static UpdatePayload Read(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return StrictJson.Parse(payload, Error, root =>
        {
            StrictJson json = StrictJson.Object(
                root, Error, "requestId", "revision", "status", "decidedOption", "decidedAt", "comments", "answered");
            long revision = json.Long("revision");
            RequestStatus status = json.Enum<RequestStatus>("status");
            if (revision < 1 || status == RequestStatus.Draft)
            {
                throw new IdentityException(Error);
            }

            return new UpdatePayload(
                json.Id("requestId"),
                revision,
                status,
                json.StringOrNull("decidedOption"),
                json.TimeOrNull("decidedAt"),
                DecisionRecords.ReadComments(json, Error),
                json.Participants("answered"));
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
        IReadOnlyList<ParticipantId> answered)
    {
        RequestId = requestId;
        Revision = revision;
        Status = status;
        DecidedOptionId = decidedOptionId;
        DecidedAt = decidedAt;
        Comments = comments;
        Answered = answered;
    }

    public string RequestId { get; }

    public long Revision { get; }

    public RequestStatus Status { get; }

    public string? DecidedOptionId { get; }

    public DateTimeOffset? DecidedAt { get; }

    public IReadOnlyList<Comment> Comments { get; }

    /// <summary>The deciders who gave a verdict (ids only).</summary>
    public IReadOnlyList<ParticipantId> Answered { get; }

    /// <summary>The participant's copy <paramref name="local"/> with this update's status, decided option and
    /// comments (and no verdicts: participants do not see options of other deciders). Throws
    /// <see cref="DecisionException"/> when the result is not a valid request (an author who is not a participant,
    /// an unknown option, an answered id that is not a decider) or the ids differ; <paramref name="local"/> is
    /// unchanged either way.</summary>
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

        DecisionRecord now = local.ToRecord();
        DecisionRecord next = new()
        {
            Id = now.Id,
            Asker = now.Asker,
            Status = Status,
            Question = now.Question,
            Context = now.Context,
            Options = now.Options,
            Recommendation = now.Recommendation,
            Deciders = now.Deciders,
            Consulted = now.Consulted,
            Rule = now.Rule,
            Deadline = now.Deadline,
            DeadlineOutcome = now.DeadlineOutcome,
            Comments = Comments,
            Verdicts = [],
            DecidedOptionId = DecidedOptionId,
            DecidedAt = DecidedAt,
        };
        return DecisionRequest.FromRecord(next, time);
    }
}
