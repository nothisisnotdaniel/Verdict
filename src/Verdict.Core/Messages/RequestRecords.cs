using System.Text.Json;
using Verdict.Core.Identity;

namespace Verdict.Core.Messages;

/// <summary>Writes a <see cref="RequestRecord"/> as one JSON object and reads it back strictly (docs/messages.md):
/// the desktop keeps each request this way in <c>requests.json</c>. The reader refuses unknown, missing or duplicate
/// properties, wrong types and unknown enum names with <see cref="IdentityException"/> ("The request record is not
/// valid."); <see cref="DecisionRequest.FromRecord"/> then checks the content. <see cref="ReadVersion1"/> reads a
/// record as <c>requests.json</c> version 1 wrote it (without <c>escalatedAt</c>, <c>decidedByAsker</c> and
/// <c>contextSource</c>), <see cref="ReadVersion2"/> as version 2 wrote it (without <c>contextSource</c>).</summary>
public static class RequestRecords
{
    public const string Error = "The request record is not valid.";

    private static readonly string[] Names =
    [
        "id", "asker", "status", "question", "context", "options", "recommendation", "deciders", "consulted", "rule",
        "deadline", "outcome", "comments", "verdicts", "decidedOption", "decidedAt", "escalatedAt", "decidedByAsker",
        "contextSource",
    ];

    private static readonly string[] Version2Names = Names[..^1];

    private static readonly string[] Version1Names = Names[..^3];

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
        if (record.ContextSource is null)
        {
            writer.WriteNull("contextSource");
        }
        else
        {
            writer.WriteStartObject("contextSource");
            writer.WriteString("note", record.ContextSource.Note);
            writer.WriteString("question", record.ContextSource.QuestionKey);
            writer.WriteEndObject();
        }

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
        return Read(element, 3);
    }

    /// <summary>Reads one record object without <c>escalatedAt</c>, <c>decidedByAsker</c> and
    /// <c>contextSource</c> (as <c>requests.json</c> version 1 wrote it): not escalated, not decided by the asker,
    /// no source.</summary>
    public static RequestRecord ReadVersion1(JsonElement element)
    {
        return Read(element, 1);
    }

    /// <summary>Reads one record object without <c>contextSource</c> (as <c>requests.json</c> version 2 wrote it):
    /// no source.</summary>
    public static RequestRecord ReadVersion2(JsonElement element)
    {
        return Read(element, 2);
    }

    private static RequestRecord Read(JsonElement element, int version)
    {
        bool version1 = version == 1;
        string[] names = version switch
        {
            1 => Version1Names,
            2 => Version2Names,
            _ => Names,
        };
        StrictJson json = StrictJson.Object(element, Error, names);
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
            ContextSource = version < 3 ? null : ReadSource(json.Value("contextSource")),
        };
    }

    private static ContextSource? ReadSource(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        StrictJson source = StrictJson.Object(element, Error, "note", "question");
        try
        {
            return new ContextSource(source.String("note"), source.String("question"));
        }
        catch (ArgumentException)
        {
            throw new IdentityException(Error);
        }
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
