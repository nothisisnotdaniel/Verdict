using System.Text.Json;
using Verdict.Core.Identity;

namespace Verdict.Core.Messages;

/// <summary>The asker's answer to a suggestion, sent to its author (kind <c>suggestion-answer</c>, job 826,
/// docs/messages.md): UTF-8 JSON <c>{"requestId","suggestionId","accepted","note"}</c>. The note is the asker's
/// optional text on a rejection; an accepted answer has none.</summary>
public static class SuggestionAnswerMessages
{
    public const string Kind = "suggestion-answer";

    public const string Error = "The suggestion answer payload is not valid.";

    public static byte[] Payload(string requestId, string suggestionId, bool accepted, string? note)
    {
        ArgumentNullException.ThrowIfNull(requestId);
        ArgumentNullException.ThrowIfNull(suggestionId);
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("requestId", requestId);
            writer.WriteString("suggestionId", suggestionId);
            writer.WriteBoolean("accepted", accepted);
            StrictJson.WriteStringOrNull(writer, "note", accepted ? null : note);
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>Reads an answer payload; any other shape, or a note on an accepted answer, throws
    /// <see cref="IdentityException"/> (<see cref="Error"/>).</summary>
    public static SuggestionAnswerPayload Read(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return StrictJson.Parse(payload, Error, root =>
        {
            StrictJson json = StrictJson.Object(root, Error, "requestId", "suggestionId", "accepted", "note");
            bool accepted = json.Bool("accepted");
            string? note = json.StringOrNull("note");
            if (accepted && note is not null)
            {
                throw new IdentityException(Error);
            }

            return new SuggestionAnswerPayload(json.Id("requestId"), json.Id("suggestionId"), accepted, note);
        });
    }
}

/// <summary>A read suggestion answer payload.</summary>
public sealed class SuggestionAnswerPayload
{
    public SuggestionAnswerPayload(string requestId, string suggestionId, bool accepted, string? note)
    {
        RequestId = requestId;
        SuggestionId = suggestionId;
        Accepted = accepted;
        Note = note;
    }

    public string RequestId { get; }

    public string SuggestionId { get; }

    public bool Accepted { get; }

    /// <summary>The asker's note on a rejection, or null.</summary>
    public string? Note { get; }
}
