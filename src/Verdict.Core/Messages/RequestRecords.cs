using System.Text.Json;
using Verdict.Core.Identity;

namespace Verdict.Core.Messages;

/// <summary>Writes a <see cref="RequestRecord"/> as one JSON object and reads it back strictly (docs/messages.md):
/// the desktop keeps each request this way in <c>requests.json</c>. The reader refuses unknown, missing or duplicate
/// properties, wrong types and unknown enum names with <see cref="IdentityException"/> ("The request record is not
/// valid."); <see cref="DecisionRequest.FromRecord"/> then checks the content. <see cref="ReadVersion1"/> reads a
/// record as <c>requests.json</c> version 1 wrote it (without <c>escalatedAt</c> and <c>decidedByAsker</c>).</summary>
public static class RequestRecords
{
    public const string Error = "The request record is not valid.";

    private static readonly string[] Names =
    [
        "id", "asker", "status", "question", "context", "options", "recommendation", "deciders", "consulted", "rule",
        "deadline", "outcome", "comments", "verdicts", "decidedOption", "decidedAt", "escalatedAt", "decidedByAsker",
    ];

    private static readonly string[] Version1Names = Names[..^2];

    public static void Write(Utf8JsonWriter writer, RequestRecord record)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(record);
        writer.WriteStartObject();
        writer.WriteString("id", record.Id);
        writer.WriteString("asker", record.Asker.Value);
        writer.WriteString("status", record.Status.ToString());
        writer.WriteString("question", record.Question);
        writer.WriteString("context", record.Context);
        WriteOptions(writer, record.Options);
        StrictJson.WriteStringOrNull(writer, "recommendation", record.Recommendation);
        StrictJson.WriteStrings(writer, "deciders", record.Deciders.Select(decider => decider.Value));
        StrictJson.WriteStrings(writer, "consulted", record.Consulted.Select(person => person.Value));
        writer.WriteString("rule", record.Rule.ToString());
        StrictJson.WriteTime(writer, "deadline", record.Deadline);
        writer.WriteString("outcome", record.DeadlineOutcome.ToString());
        WriteComments(writer, record.Comments);
        writer.WriteStartArray("verdicts");
        foreach (Verdict verdict in record.Verdicts)
        {
            writer.WriteStartObject();
            writer.WriteString("decider", verdict.Decider.Value);
            writer.WriteString("optionId", verdict.OptionId);
            StrictJson.WriteTime(writer, "at", verdict.At);
            StrictJson.WriteStringOrNull(writer, "reason", verdict.Reason);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        StrictJson.WriteStringOrNull(writer, "decidedOption", record.DecidedOptionId);
        StrictJson.WriteTime(writer, "decidedAt", record.DecidedAt);
        StrictJson.WriteTime(writer, "escalatedAt", record.EscalatedAt);
        writer.WriteBoolean("decidedByAsker", record.DecidedByAsker);
        writer.WriteEndObject();
    }

    /// <summary>The record as UTF-8 JSON bytes.</summary>
    public static byte[] ToBytes(RequestRecord record)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            Write(writer, record);
        }

        return stream.ToArray();
    }

    /// <summary>Reads one record object (shape and types only).</summary>
    public static RequestRecord Read(JsonElement element)
    {
        return Read(element, version1: false);
    }

    /// <summary>Reads one record object without <c>escalatedAt</c> and <c>decidedByAsker</c> (as
    /// <c>requests.json</c> version 1 wrote it): not escalated, not decided by the asker.</summary>
    public static RequestRecord ReadVersion1(JsonElement element)
    {
        return Read(element, version1: true);
    }

    private static RequestRecord Read(JsonElement element, bool version1)
    {
        StrictJson json = StrictJson.Object(element, Error, version1 ? Version1Names : Names);
        List<Verdict> verdicts = [];
        foreach (JsonElement item in json.Array("verdicts"))
        {
            StrictJson verdict = StrictJson.Object(item, Error, "decider", "optionId", "at", "reason");
            verdicts.Add(new Verdict(
                verdict.ParticipantOf("decider"),
                verdict.String("optionId"),
                verdict.Time("at"),
                verdict.StringOrNull("reason")));
        }

        return new RequestRecord
        {
            Id = json.Id("id"),
            Asker = json.ParticipantOf("asker"),
            Status = json.Enum<RequestStatus>("status"),
            Question = json.String("question"),
            Context = json.String("context"),
            Options = ReadOptions(json, Error),
            Recommendation = json.StringOrNull("recommendation"),
            Deciders = json.Participants("deciders"),
            Consulted = json.Participants("consulted"),
            Rule = json.Enum<DecisionRule>("rule"),
            Deadline = json.TimeOrNull("deadline"),
            DeadlineOutcome = json.Enum<DeadlineOutcome>("outcome"),
            Comments = ReadComments(json, Error),
            Verdicts = verdicts,
            DecidedOptionId = json.StringOrNull("decidedOption"),
            DecidedAt = json.TimeOrNull("decidedAt"),
            EscalatedAt = version1 ? null : json.TimeOrNull("escalatedAt"),
            DecidedByAsker = !version1 && json.Bool("decidedByAsker"),
        };
    }

    /// <summary>Reads a record from UTF-8 JSON bytes (shape and types only).</summary>
    public static RequestRecord FromBytes(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return StrictJson.Parse(bytes, Error, Read);
    }

    internal static void WriteOptions(Utf8JsonWriter writer, IEnumerable<DecisionOption> options)
    {
        writer.WriteStartArray("options");
        foreach (DecisionOption option in options)
        {
            writer.WriteStartObject();
            writer.WriteString("id", option.Id);
            writer.WriteString("title", option.Title);
            StrictJson.WriteStrings(writer, "pros", option.Pros);
            StrictJson.WriteStrings(writer, "cons", option.Cons);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    internal static List<DecisionOption> ReadOptions(StrictJson json, string error)
    {
        List<DecisionOption> options = [];
        foreach (JsonElement item in json.Array("options"))
        {
            StrictJson option = StrictJson.Object(item, error, "id", "title", "pros", "cons");
            string id = option.String("id");
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new IdentityException(error);
            }

            options.Add(new DecisionOption(id, option.String("title"), option.Strings("pros"), option.Strings("cons")));
        }

        return options;
    }

    internal static void WriteComments(Utf8JsonWriter writer, IEnumerable<Comment> comments)
    {
        writer.WriteStartArray("comments");
        foreach (Comment comment in comments)
        {
            writer.WriteStartObject();
            writer.WriteString("author", comment.Author.Value);
            StrictJson.WriteTime(writer, "at", comment.At);
            writer.WriteString("text", comment.Text);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    internal static List<Comment> ReadComments(StrictJson json, string error)
    {
        List<Comment> comments = [];
        foreach (JsonElement item in json.Array("comments"))
        {
            StrictJson comment = StrictJson.Object(item, error, "author", "at", "text");
            comments.Add(new Comment(comment.ParticipantOf("author"), comment.Time("at"), comment.String("text")));
        }

        return comments;
    }
}
