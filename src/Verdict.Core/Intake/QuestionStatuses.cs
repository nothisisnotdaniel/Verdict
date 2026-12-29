using System.Text.Json;
using Verdict.Core.Identity;
using Verdict.Core.Messages;

namespace Verdict.Core.Intake;

/// <summary>The file format of a question's status, which Verdict writes for Context to <c>context-status/</c>
/// (docs/context-status.md), at most <see cref="MaxFileBytes"/>. <see cref="Read"/> is strict: any other shape,
/// version or state, and every value <see cref="QuestionStatus"/> or <see cref="ContextSource"/> refuses, throws
/// <see cref="IdentityException"/> with <see cref="Error"/>. No file access here.</summary>
public static class QuestionStatuses
{
    public const string Error = "The question status is not valid.";

    /// <summary>The folder in the data folder that Context reads.</summary>
    public const string FolderName = "context-status";

    public const int MaxFileBytes = 4096;

    private const string Extension = ".json";

    private const int Version = 1;

    /// <summary>True for a request id (<see cref="StrictJson.IsId"/>) plus <c>.json</c>: the only names to read
    /// (Verdict writes <c>&lt;id&gt;.tmp</c> and renames it).</summary>
    public static bool IsFileName(string? name)
    {
        return name is not null
            && name.EndsWith(Extension, StringComparison.Ordinal)
            && StrictJson.IsId(name[..^Extension.Length]);
    }

    /// <summary>The name of the status file of <paramref name="request"/>, a request id.</summary>
    public static string FileName(string request)
    {
        return request + Extension;
    }

    /// <summary>The status as file bytes (UTF-8 JSON).</summary>
    public static byte[] Write(QuestionStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", Version);
            writer.WriteString("note", status.Source.Note);
            writer.WriteString("questionKey", status.Source.QuestionKey);
            writer.WriteString("request", status.Request);
            writer.WriteNumber("round", status.Round);
            writer.WriteString("state", NameOf(status.State));
            WriteCount(writer, "verdictsGiven", status.VerdictsGiven);
            WriteCount(writer, "verdictsNeeded", status.VerdictsNeeded);
            StrictJson.WriteTime(writer, "due", status.Due);
            StrictJson.WriteTime(writer, "updated", status.Updated);
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>Reads a status strictly; see the class summary for what is refused.</summary>
    public static QuestionStatus Read(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length > MaxFileBytes)
        {
            throw new IdentityException(Error);
        }

        return StrictJson.Parse(bytes, Error, root =>
        {
            StrictJson json = StrictJson.Object(
                root, Error, "version", "note", "questionKey", "request", "round", "state", "verdictsGiven",
                "verdictsNeeded", "due", "updated");
            if (json.Long("version") != Version)
            {
                throw new IdentityException(Error);
            }

            // ContextSource and QuestionStatus refuse a bad value with ArgumentException, which Parse turns into
            // Error.
            return new QuestionStatus(
                new ContextSource(json.String("note"), json.String("questionKey")),
                json.String("request"),
                json.Int("round"),
                StateOf(json.String("state")),
                json.IntOrNull("verdictsGiven"),
                json.IntOrNull("verdictsNeeded"),
                json.TimeOrNull("due"),
                json.Time("updated"));
        });
    }

    /// <summary>The status of <paramref name="record"/> at <paramref name="updated"/>, or null when it did not come
    /// from Context. A decided record is superseded once a request of the same asker in <paramref name="all"/> names
    /// its id and current round and has itself been decided, now or in a past round.</summary>
    public static QuestionStatus? Of(RequestRecord record, IEnumerable<RequestRecord> all, DateTimeOffset updated)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(all);
        if (record.ContextSource is not { } source)
        {
            return null;
        }

        QuestionState state = record.Status switch
        {
            RequestStatus.Draft => QuestionState.Draft,
            RequestStatus.Open => QuestionState.Open,
            RequestStatus.Decided => IsSuperseded(record, all) ? QuestionState.Superseded : QuestionState.Decided,
            RequestStatus.Undecided => QuestionState.Undecided,
            RequestStatus.Withdrawn => QuestionState.Withdrawn,
            _ => throw new ArgumentOutOfRangeException(nameof(record)),
        };
        bool open = state == QuestionState.Open;
        return new QuestionStatus(
            source,
            record.Id,
            record.Round,
            state,
            open ? record.Verdicts.Count : null,
            open ? record.Deciders.Count : null,
            open ? record.Deadline : null,
            updated);
    }

    /// <summary>The status of a discarded draft (a draft is always in round 1).</summary>
    public static QuestionStatus Discarded(ContextSource source, string request, DateTimeOffset updated)
    {
        return new QuestionStatus(source, request, 1, QuestionState.Discarded, null, null, null, updated);
    }

    private static bool IsSuperseded(RequestRecord record, IEnumerable<RequestRecord> all)
    {
        DecisionRef decision = new(record.Id, record.Round);
        return all.Any(other => other.Asker == record.Asker
            && other.Supersedes == decision
            && (other.Status == RequestStatus.Decided || other.PastRounds.Count > 0));
    }

    private static void WriteCount(Utf8JsonWriter writer, string name, int? count)
    {
        if (count is { } value)
        {
            writer.WriteNumber(name, value);
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    private static string NameOf(QuestionState state)
    {
        return state switch
        {
            QuestionState.Draft => "draft",
            QuestionState.Open => "open",
            QuestionState.Decided => "decided",
            QuestionState.Undecided => "undecided",
            QuestionState.Withdrawn => "withdrawn",
            QuestionState.Superseded => "superseded",
            QuestionState.Discarded => "discarded",
            _ => throw new ArgumentOutOfRangeException(nameof(state)),
        };
    }

    private static QuestionState StateOf(string name)
    {
        return name switch
        {
            "draft" => QuestionState.Draft,
            "open" => QuestionState.Open,
            "decided" => QuestionState.Decided,
            "undecided" => QuestionState.Undecided,
            "withdrawn" => QuestionState.Withdrawn,
            "superseded" => QuestionState.Superseded,
            "discarded" => QuestionState.Discarded,
            _ => throw new IdentityException(Error),
        };
    }
}
