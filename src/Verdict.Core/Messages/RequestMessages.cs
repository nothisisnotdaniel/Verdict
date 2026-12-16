using System.Text.Json;
using Verdict.Core.Identity;

namespace Verdict.Core.Messages;

/// <summary>A request as the asker sends it to each participant (kind <c>request</c>, docs/messages.md): UTF-8 JSON
/// <c>{"id","question","context","options":[{"id","title","pros","cons"}],"recommendation","deciders","consulted",
/// "rule","deadline","outcome"}</c>. It names no asker: the asker is the key that signed the message.</summary>
public static class RequestMessages
{
    public const string Kind = "request";

    public const string Error = "The request payload is not valid.";

    private static readonly string[] Names =
    [
        "id", "question", "context", "options", "recommendation", "deciders", "consulted", "rule", "deadline",
        "outcome",
    ];

    /// <summary>The payload bytes of an open request.</summary>
    public static byte[] Payload(DecisionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("id", request.Id);
            writer.WriteString("question", request.Question);
            writer.WriteString("context", request.Context);
            RequestRecords.WriteOptions(writer, request.Options);
            StrictJson.WriteStringOrNull(writer, "recommendation", request.Recommendation);
            StrictJson.WriteStrings(writer, "deciders", request.Deciders.Select(decider => decider.Value));
            StrictJson.WriteStrings(writer, "consulted", request.Consulted.Select(person => person.Value));
            writer.WriteString("rule", request.Rule.ToString());
            StrictJson.WriteTime(writer, "deadline", request.Deadline);
            writer.WriteString("outcome", request.DeadlineOutcome.ToString());
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>The participant's copy of a request <paramref name="asker"/> sent: open, with no comments or
    /// verdicts. A payload of the wrong shape throws <see cref="IdentityException"/> (<see cref="Error"/>); a request
    /// the model refuses (<see cref="DecisionRequest.FromRecord"/>) throws <see cref="DecisionException"/>.</summary>
    public static DecisionRequest Read(ParticipantId asker, byte[] payload, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(asker);
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(time);
        RequestRecord record = StrictJson.Parse(payload, Error, root =>
        {
            StrictJson json = StrictJson.Object(root, Error, Names);
            return new RequestRecord
            {
                Id = json.Id("id"),
                Asker = asker,
                Status = RequestStatus.Open,
                Question = json.String("question"),
                Context = json.String("context"),
                Options = RequestRecords.ReadOptions(json, Error),
                Recommendation = json.StringOrNull("recommendation"),
                Deciders = json.Participants("deciders"),
                Consulted = json.Participants("consulted"),
                Rule = json.Enum<DecisionRule>("rule"),
                Deadline = json.TimeOrNull("deadline"),
                DeadlineOutcome = json.Enum<DeadlineOutcome>("outcome"),
                Comments = [],
                Verdicts = [],
                DecidedOptionId = null,
                DecidedAt = null,
                EscalatedAt = null,
                DecidedByAsker = false,
            };
        });
        return DecisionRequest.FromRecord(record, time);
    }
}
