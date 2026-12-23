using System.Globalization;
using System.Text.Json;

namespace Verdict.Core.Outputs;

/// <summary>
/// The version-1 decision JSON that the <c>context</c> and <c>webhook</c> channels hand on (UTF-8, no BOM). Peer text
/// is stored as given, JSON-escaped; times are UTC ISO 8601 ending in <c>Z</c>. <see cref="Read"/> gives the record
/// back or throws <see cref="DecisionJsonException"/> with a fixed text. Schema: docs/outputs.md.
/// </summary>
public static class DecisionJson
{
    public const int Version = 1;

    /// <summary>The largest input <see cref="Read"/> takes.</summary>
    public const int MaxBytes = 1024 * 1024;

    public const string InvalidJson = "The decision JSON is not valid JSON.";
    public const string WrongVersion = "The decision JSON has an unsupported version.";
    public const string BadField = "The decision JSON has a missing field or a field of the wrong kind.";
    public const string BadRecord = "The decision JSON does not describe a valid decision.";
    public const string TooLarge = "The decision JSON is larger than 1 MB.";

    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'";

    /// <summary>The JSON text of the record as UTF-8 bytes.</summary>
    public static byte[] Write(DecisionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        using MemoryStream stream = new();
        using (Utf8JsonWriter json = new(stream))
        {
            json.WriteStartObject();
            json.WriteNumber("version", Version);
            json.WriteString("id", record.Id);
            json.WriteString("asker", record.Asker.Value);
            json.WriteString("question", record.Question);
            json.WriteString("context", record.Context);
            json.WriteStartArray("options");
            foreach (DecisionOption option in record.Options)
            {
                json.WriteStartObject();
                json.WriteString("id", option.Id);
                json.WriteString("title", option.Title);
                WriteTexts(json, "pros", option.Pros);
                WriteTexts(json, "cons", option.Cons);
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteString("recommendation", record.Recommendation);
            WriteTexts(json, "deciders", record.Deciders.Select(decider => decider.Value));
            WriteTexts(json, "consulted", record.Consulted.Select(person => person.Value));
            json.WriteString("rule", RuleName(record.Rule));
            json.WriteStartArray("verdicts");
            foreach (Verdict verdict in record.Verdicts)
            {
                json.WriteStartObject();
                json.WriteString("decider", verdict.Decider.Value);
                json.WriteString("option", verdict.OptionId);
                json.WriteString("at", Time(verdict.At));
                json.WriteString("reason", verdict.Reason);
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteString("decidedOption", record.DecidedOption.Id);
            json.WriteString("decidedAt", Time(record.DecidedAt));
            if (record.ContextSource is null)
            {
                json.WriteNull("contextSource");
            }
            else
            {
                json.WriteStartObject("contextSource");
                json.WriteString("note", record.ContextSource.Note);
                json.WriteString("question", record.ContextSource.QuestionKey);
                json.WriteEndObject();
            }

            json.WriteNumber("round", record.Round);
            if (record.Supersedes is null)
            {
                json.WriteNull("supersedes");
            }
            else
            {
                json.WriteStartObject("supersedes");
                json.WriteString("id", record.Supersedes.RequestId);
                json.WriteNumber("round", record.Supersedes.Round);
                json.WriteEndObject();
            }

            json.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>The record in <paramref name="json"/> (UTF-8). Unknown fields are ignored; a document without
    /// <c>round</c> and <c>supersedes</c> (written before rounds existed) reads as round 1, superseding nothing. A
    /// round below 1 or a bad <c>supersedes</c> is <see cref="BadRecord"/>, and so is an <c>id</c> or
    /// <c>supersedes.id</c> that is not a usable request id (<see cref="AdrDocument.IsUsableRequestId"/>: 1 to 100 of
    /// A-Z, a-z, 0-9, '.', '_', ':' or '-').</summary>
    public static DecisionRecord Read(ReadOnlySpan<byte> json)
    {
        if (json.Length > MaxBytes)
        {
            throw new DecisionJsonException(TooLarge);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json.ToArray());
        }
        catch (JsonException)
        {
            throw new DecisionJsonException(InvalidJson);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new DecisionJsonException(BadField);
            }

            JsonElement version = Field(root, "version", JsonValueKind.Number);
            if (!version.TryGetInt32(out int number) || number != Version)
            {
                throw new DecisionJsonException(WrongVersion);
            }

            try
            {
                return ReadRecord(root);
            }
            catch (ArgumentException)
            {
                throw new DecisionJsonException(BadRecord);
            }
        }
    }

    /// <summary>The JSON name of a rule: <c>single-owner</c>, <c>all-agree</c>, <c>majority</c> or
    /// <c>consult-then-owner</c>.</summary>
    public static string RuleName(DecisionRule rule)
    {
        return rule switch
        {
            DecisionRule.SingleOwner => "single-owner",
            DecisionRule.AllAgree => "all-agree",
            DecisionRule.Majority => "majority",
            DecisionRule.ConsultThenOwner => "consult-then-owner",
            _ => throw new ArgumentOutOfRangeException(nameof(rule)),
        };
    }

    private static DecisionRecord ReadRecord(JsonElement root)
    {
        List<DecisionOption> options = [];
        foreach (JsonElement option in Field(root, "options", JsonValueKind.Array).EnumerateArray())
        {
            RequireObject(option);
            options.Add(new DecisionOption(
                Text(option, "id"),
                Text(option, "title"),
                Texts(option, "pros"),
                Texts(option, "cons")));
        }

        List<Verdict> verdicts = [];
        foreach (JsonElement verdict in Field(root, "verdicts", JsonValueKind.Array).EnumerateArray())
        {
            RequireObject(verdict);
            verdicts.Add(new Verdict(
                new ParticipantId(Text(verdict, "decider")),
                Text(verdict, "option"),
                ParseTime(Text(verdict, "at")),
                OptionalText(verdict, "reason")));
        }

        return new DecisionRecord(
            RequestId(root),
            new ParticipantId(Text(root, "asker")),
            Text(root, "question"),
            Text(root, "context"),
            options,
            OptionalText(root, "recommendation"),
            Texts(root, "deciders").Select(decider => new ParticipantId(decider)),
            Texts(root, "consulted").Select(person => new ParticipantId(person)),
            ParseRule(Text(root, "rule")),
            verdicts,
            Text(root, "decidedOption"),
            ParseTime(Text(root, "decidedAt")),
            ReadContextSource(root),
            ReadRound(root),
            ReadSupersedes(root));
    }

    /// <summary>The top-level <c>id</c>: a string (else <see cref="BadField"/>) that is a usable request id (else
    /// <see cref="BadRecord"/>).</summary>
    private static string RequestId(JsonElement root)
    {
        string id = Text(root, "id");
        if (!AdrDocument.IsUsableRequestId(id))
        {
            throw new DecisionJsonException(BadRecord);
        }

        return id;
    }

    private static int ReadRound(JsonElement root)
    {
        if (!root.TryGetProperty("round", out JsonElement value))
        {
            return 1;
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int round) || round < 1)
        {
            throw new DecisionJsonException(BadRecord);
        }

        return round;
    }

    private static DecisionRef? ReadSupersedes(JsonElement root)
    {
        if (!root.TryGetProperty("supersedes", out JsonElement value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Object
            || !value.TryGetProperty("id", out JsonElement id)
            || id.ValueKind != JsonValueKind.String
            || !AdrDocument.IsUsableRequestId(id.GetString()!)
            || !value.TryGetProperty("round", out JsonElement round)
            || round.ValueKind != JsonValueKind.Number
            || !round.TryGetInt32(out int number)
            || number < 1)
        {
            throw new DecisionJsonException(BadRecord);
        }

        return new DecisionRef(id.GetString()!, number);
    }

    private static ContextSource? ReadContextSource(JsonElement root)
    {
        if (!root.TryGetProperty("contextSource", out JsonElement source))
        {
            throw new DecisionJsonException(BadField);
        }

        if (source.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        RequireObject(source);
        return new ContextSource(Text(source, "note"), Text(source, "question"));
    }

    private static void WriteTexts(Utf8JsonWriter json, string name, IEnumerable<string> texts)
    {
        json.WriteStartArray(name);
        foreach (string text in texts)
        {
            json.WriteStringValue(text);
        }

        json.WriteEndArray();
    }

    private static string Time(DateTimeOffset time)
    {
        return time.UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture);
    }

    private static DateTimeOffset ParseTime(string text)
    {
        if (!DateTime.TryParseExact(
                text,
                TimeFormat,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTime time))
        {
            throw new DecisionJsonException(BadField);
        }

        return new DateTimeOffset(time, TimeSpan.Zero);
    }

    private static DecisionRule ParseRule(string text)
    {
        return text switch
        {
            "single-owner" => DecisionRule.SingleOwner,
            "all-agree" => DecisionRule.AllAgree,
            "majority" => DecisionRule.Majority,
            "consult-then-owner" => DecisionRule.ConsultThenOwner,
            _ => throw new DecisionJsonException(BadField),
        };
    }

    private static void RequireObject(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new DecisionJsonException(BadField);
        }
    }

    private static JsonElement Field(JsonElement parent, string name, JsonValueKind kind)
    {
        if (!parent.TryGetProperty(name, out JsonElement value) || value.ValueKind != kind)
        {
            throw new DecisionJsonException(BadField);
        }

        return value;
    }

    private static string Text(JsonElement parent, string name)
    {
        return Field(parent, name, JsonValueKind.String).GetString()!;
    }

    /// <summary>A string or null; the field itself must be there.</summary>
    private static string? OptionalText(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out JsonElement value))
        {
            throw new DecisionJsonException(BadField);
        }

        return value.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.String => value.GetString(),
            _ => throw new DecisionJsonException(BadField),
        };
    }

    private static List<string> Texts(JsonElement parent, string name)
    {
        List<string> texts = [];
        foreach (JsonElement item in Field(parent, name, JsonValueKind.Array).EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw new DecisionJsonException(BadField);
            }

            texts.Add(item.GetString()!);
        }

        return texts;
    }
}

/// <summary>A refused decision JSON. The message is a fixed text from <see cref="DecisionJson"/>; it never contains
/// text from the input.</summary>
public sealed class DecisionJsonException : Exception
{
    public DecisionJsonException(string message)
        : base(message)
    {
    }
}
