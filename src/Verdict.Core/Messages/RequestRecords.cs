using System.Text.Json;
using Verdict.Core.Identity;

namespace Verdict.Core.Messages;

/// <summary>Writes a <see cref="RequestRecord"/> as one JSON object and reads it back strictly (docs/messages.md):
/// the desktop keeps each request this way in <c>requests.json</c>. The reader refuses unknown, missing or duplicate
/// properties, wrong types and unknown enum names with <see cref="IdentityException"/> ("The request record is not
/// valid."); <see cref="DecisionRequest.FromRecord"/> then checks the content. <see cref="ReadVersion1"/> reads a
/// record as <c>requests.json</c> version 1 wrote it (without <c>escalatedAt</c>, <c>decidedByAsker</c>,
/// <c>contextSource</c>, <c>round</c>, <c>pastRounds</c> and <c>supersedes</c>), <see cref="ReadVersion2"/> one as
/// version 2 wrote it (without <c>contextSource</c>, <c>round</c>, <c>pastRounds</c> and <c>supersedes</c>), and
/// <see cref="ReadVersion3"/> one as version 3 wrote it (without <c>round</c>, <c>pastRounds</c> and
/// <c>supersedes</c>), and <see cref="ReadVersion5"/> one as versions 4 and 5 wrote it (without <c>suggestions</c> and
/// <c>argumentsChangedAt</c>, job 826).</summary>
public static class RequestRecords
{
    public const string Error = "The request record is not valid.";

    private static readonly string[] Names =
    [
        "id", "asker", "status", "question", "context", "options", "recommendation", "deciders", "consulted", "rule",
        "deadline", "outcome", "comments", "verdicts", "decidedOption", "decidedAt", "escalatedAt", "decidedByAsker",
        "contextSource", "round", "pastRounds", "supersedes", "suggestions", "argumentsChangedAt",
    ];

    private static readonly string[] Version5Names = Names[..^2];

    private static readonly string[] Version3Names = Names[..^5];

    private static readonly string[] Version2Names = Names[..^6];

    private static readonly string[] Version1Names = Names[..^8];

    private static readonly string[] SuggestionNames =
    [
        "id", "author", "at", "change", "optionId", "index", "old", "text", "pros", "cons", "reason", "status", "note",
    ];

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
        WriteVerdicts(writer, record.Verdicts);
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

        writer.WriteNumber("round", record.Round);
        writer.WriteStartArray("pastRounds");
        foreach (DecisionRound past in record.PastRounds)
        {
            writer.WriteStartObject();
            writer.WriteNumber("round", past.Round);
            writer.WriteString("decidedOption", past.DecidedOptionId);
            StrictJson.WriteTime(writer, "decidedAt", past.DecidedAt);
            WriteVerdicts(writer, past.Verdicts);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        WriteRef(writer, "supersedes", record.Supersedes);
        writer.WriteStartArray("suggestions");
        foreach (Suggestion suggestion in record.Suggestions)
        {
            writer.WriteStartObject();
            writer.WriteString("id", suggestion.Id);
            writer.WriteString("author", suggestion.Author.Value);
            StrictJson.WriteTime(writer, "at", suggestion.At);
            SuggestionMessages.WriteEdit(writer, suggestion.Edit);
            StrictJson.WriteStringOrNull(writer, "reason", suggestion.Reason);
            writer.WriteString("status", suggestion.Status.ToString());
            StrictJson.WriteStringOrNull(writer, "note", suggestion.Note);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        StrictJson.WriteTime(writer, "argumentsChangedAt", record.ArgumentsChangedAt);
        writer.WriteEndObject();
    }

    /// <summary>Writes a decision ref as <c>{"id","round"}</c>, or null.</summary>
    internal static void WriteRef(Utf8JsonWriter writer, string name, DecisionRef? reference)
    {
        if (reference is null)
        {
            writer.WriteNull(name);
            return;
        }

        writer.WriteStartObject(name);
        writer.WriteString("id", reference.RequestId);
        writer.WriteNumber("round", reference.Round);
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
        return Read(element, 6);
    }

    /// <summary>Reads one record object without <c>suggestions</c> and <c>argumentsChangedAt</c> (as
    /// <c>requests.json</c> versions 4 and 5 wrote it): no suggestions, arguments not changed.</summary>
    public static RequestRecord ReadVersion5(JsonElement element)
    {
        return Read(element, 5);
    }

    /// <summary>Reads one record object without <c>escalatedAt</c>, <c>decidedByAsker</c>, <c>contextSource</c>,
    /// <c>round</c>, <c>pastRounds</c> and <c>supersedes</c> (as <c>requests.json</c> version 1 wrote it): not
    /// escalated, not decided by the asker, no source, round 1, no past rounds, superseding nothing.</summary>
    public static RequestRecord ReadVersion1(JsonElement element)
    {
        return Read(element, 1);
    }

    /// <summary>Reads one record object without <c>contextSource</c>, <c>round</c>, <c>pastRounds</c> and
    /// <c>supersedes</c> (as <c>requests.json</c> version 2 wrote it): no source, round 1, no past rounds,
    /// superseding nothing.</summary>
    public static RequestRecord ReadVersion2(JsonElement element)
    {
        return Read(element, 2);
    }

    /// <summary>Reads one record object without <c>round</c>, <c>pastRounds</c> and <c>supersedes</c> (as
    /// <c>requests.json</c> version 3 wrote it): round 1, no past rounds, superseding nothing.</summary>
    public static RequestRecord ReadVersion3(JsonElement element)
    {
        return Read(element, 3);
    }

    private static RequestRecord Read(JsonElement element, int version)
    {
        StrictJson json = StrictJson.Object(
            element, Error, version switch
            {
                1 => Version1Names,
                2 => Version2Names,
                3 => Version3Names,
                5 => Version5Names,
                _ => Names,
            });
        List<DecisionRound> pastRounds = [];
        if (version >= 4)
        {
            foreach (JsonElement item in json.Array("pastRounds"))
            {
                StrictJson past = StrictJson.Object(item, Error, "round", "decidedOption", "decidedAt", "verdicts");
                int number = past.Int("round");
                string option = past.String("decidedOption");
                if (number < 1 || string.IsNullOrWhiteSpace(option))
                {
                    throw new IdentityException(Error);
                }

                pastRounds.Add(new DecisionRound(number, option, past.Time("decidedAt"), ReadVerdicts(past)));
            }
        }

        int round = version >= 4 ? json.Int("round") : 1;
        if (round < 1)
        {
            throw new IdentityException(Error);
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
            Verdicts = ReadVerdicts(json),
            DecidedOptionId = json.StringOrNull("decidedOption"),
            DecidedAt = json.TimeOrNull("decidedAt"),
            EscalatedAt = version == 1 ? null : json.TimeOrNull("escalatedAt"),
            DecidedByAsker = version > 1 && json.Bool("decidedByAsker"),
            ContextSource = version < 3 ? null : ReadSource(json.Value("contextSource")),
            Round = round,
            PastRounds = pastRounds,
            Supersedes = version >= 4 ? ReadRef(json, "supersedes", Error) : null,
            Suggestions = version >= 6 ? ReadSuggestions(json) : [],
            ArgumentsChangedAt = version >= 6 ? json.TimeOrNull("argumentsChangedAt") : null,
        };
    }

    private static List<Suggestion> ReadSuggestions(StrictJson json)
    {
        List<Suggestion> suggestions = [];
        foreach (JsonElement item in json.Array("suggestions"))
        {
            StrictJson suggestion = StrictJson.Object(item, Error, SuggestionNames);
            string id = suggestion.Id("id");
            ParticipantId author = suggestion.ParticipantOf("author");
            DateTimeOffset at = suggestion.Time("at");
            SuggestionEdit edit = SuggestionMessages.ReadEdit(suggestion, Error);
            string? reason = suggestion.StringOrNull("reason");
            SuggestionStatus status = suggestion.Enum<SuggestionStatus>("status");
            string? note = suggestion.StringOrNull("note");
            if (note is not null && status != SuggestionStatus.Rejected)
            {
                throw new IdentityException(Error);
            }

            suggestions.Add(new Suggestion(id, author, at, edit, reason, status, note));
        }

        return suggestions;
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

    /// <summary>Reads a decision ref <c>{"id","round"}</c> (a request id and a round of 1 or more), or null.</summary>
    internal static DecisionRef? ReadRef(StrictJson json, string name, string error)
    {
        JsonElement value = json.Value(name);
        if (value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        StrictJson reference = StrictJson.Object(value, error, "id", "round");
        int round = reference.Int("round");
        if (round < 1)
        {
            throw new IdentityException(error);
        }

        return new DecisionRef(reference.Id("id"), round);
    }

    private static void WriteVerdicts(Utf8JsonWriter writer, IEnumerable<Verdict> verdicts)
    {
        writer.WriteStartArray("verdicts");
        foreach (Verdict verdict in verdicts)
        {
            writer.WriteStartObject();
            writer.WriteString("decider", verdict.Decider.Value);
            writer.WriteString("optionId", verdict.OptionId);
            StrictJson.WriteTime(writer, "at", verdict.At);
            StrictJson.WriteStringOrNull(writer, "reason", verdict.Reason);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static List<Verdict> ReadVerdicts(StrictJson json)
    {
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

        return verdicts;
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
