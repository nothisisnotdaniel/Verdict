using System.Text.Json;
using Verdict.Core.Identity;

namespace Verdict.Core.Messages;

/// <summary>A suggestion a decider or consulted person sends to the asker (kind <c>suggestion</c>, job 826,
/// docs/messages.md): UTF-8 JSON <c>{"requestId","suggestionId","change","optionId","index","old","text","pros",
/// "cons","reason"}</c>, with only the fields its change uses set (the others null or empty, see
/// <see cref="SuggestionEdit"/>). It names no author: the author is the key that signed the message. The
/// suggestionId (chosen by the author) lets the asker drop a replayed suggestion and names it in the answer.</summary>
public static class SuggestionMessages
{
    public const string Kind = "suggestion";

    public const string Error = "The suggestion payload is not valid.";

    public static byte[] Payload(string requestId, string suggestionId, SuggestionEdit edit, string? reason)
    {
        ArgumentNullException.ThrowIfNull(requestId);
        ArgumentNullException.ThrowIfNull(suggestionId);
        ArgumentNullException.ThrowIfNull(edit);
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("requestId", requestId);
            writer.WriteString("suggestionId", suggestionId);
            WriteEdit(writer, edit);
            StrictJson.WriteStringOrNull(writer, "reason", reason);
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>Reads a suggestion payload; any other shape, or a field that does not fit its change, throws
    /// <see cref="IdentityException"/> (<see cref="Error"/>).</summary>
    public static SuggestionPayload Read(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return StrictJson.Parse(payload, Error, root =>
        {
            StrictJson json = StrictJson.Object(
                root, Error, "requestId", "suggestionId", "change", "optionId", "index", "old", "text", "pros", "cons",
                "reason");
            return new SuggestionPayload(
                json.Id("requestId"), json.Id("suggestionId"), ReadEdit(json, Error), json.StringOrNull("reason"));
        });
    }

    /// <summary>Writes the fields <c>change</c>, <c>optionId</c>, <c>index</c>, <c>old</c>, <c>text</c>,
    /// <c>pros</c> and <c>cons</c> of <paramref name="edit"/> (also used by the record shape).</summary>
    internal static void WriteEdit(Utf8JsonWriter writer, SuggestionEdit edit)
    {
        writer.WriteString("change", edit.Change.ToString());
        StrictJson.WriteStringOrNull(writer, "optionId", edit.OptionId);
        if (edit.Index is { } index)
        {
            writer.WriteNumber("index", index);
        }
        else
        {
            writer.WriteNull("index");
        }

        StrictJson.WriteStringOrNull(writer, "old", edit.Old);
        StrictJson.WriteStringOrNull(writer, "text", edit.Text);
        StrictJson.WriteStrings(writer, "pros", edit.Pros);
        StrictJson.WriteStrings(writer, "cons", edit.Cons);
    }

    /// <summary>Reads the fields <see cref="WriteEdit"/> writes; a combination that does not fit the change throws
    /// <see cref="IdentityException"/> with <paramref name="error"/>.</summary>
    internal static SuggestionEdit ReadEdit(StrictJson json, string error)
    {
        SuggestionChange change = json.Enum<SuggestionChange>("change");
        string? optionId = json.StringOrNull("optionId");
        int? index = json.IntOrNull("index");
        string? old = json.StringOrNull("old");
        string? text = json.StringOrNull("text");
        IReadOnlyList<string> pros = json.Strings("pros");
        IReadOnlyList<string> cons = json.Strings("cons");
        if (!SuggestionEdit.Fits(change, optionId, index, old, text, pros.ToArray(), cons.ToArray()))
        {
            throw new IdentityException(error);
        }

        return new SuggestionEdit(change, optionId, index, old, text, pros, cons);
    }
}

/// <summary>A read suggestion payload.</summary>
public sealed class SuggestionPayload
{
    public SuggestionPayload(string requestId, string suggestionId, SuggestionEdit edit, string? reason)
    {
        RequestId = requestId;
        SuggestionId = suggestionId;
        Edit = edit;
        Reason = reason;
    }

    public string RequestId { get; }

    public string SuggestionId { get; }

    public SuggestionEdit Edit { get; }

    public string? Reason { get; }
}
