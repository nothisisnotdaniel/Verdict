using System.Text.Json;
using Verdict.Core.Identity;

namespace Verdict.Core.Messages;

/// <summary>A comment a participant sends to the asker (kind <c>comment</c>, docs/messages.md): UTF-8 JSON
/// <c>{"requestId","commentId","text"}</c>. It names no author: the author is the key that signed the message. The
/// commentId (chosen by the author) lets the asker drop a replayed comment.</summary>
public static class CommentMessages
{
    public const string Kind = "comment";

    public const string Error = "The comment payload is not valid.";

    public static byte[] Payload(string requestId, string commentId, string text)
    {
        ArgumentNullException.ThrowIfNull(requestId);
        ArgumentNullException.ThrowIfNull(commentId);
        ArgumentNullException.ThrowIfNull(text);
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("requestId", requestId);
            writer.WriteString("commentId", commentId);
            writer.WriteString("text", text);
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>Reads a comment payload; any other shape throws <see cref="IdentityException"/>
    /// (<see cref="Error"/>).</summary>
    public static CommentPayload Read(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return StrictJson.Parse(payload, Error, root =>
        {
            StrictJson json = StrictJson.Object(root, Error, "requestId", "commentId", "text");
            return new CommentPayload(json.Id("requestId"), json.Id("commentId"), json.String("text"));
        });
    }
}

/// <summary>A read comment payload.</summary>
public sealed class CommentPayload
{
    public CommentPayload(string requestId, string commentId, string text)
    {
        RequestId = requestId;
        CommentId = commentId;
        Text = text;
    }

    public string RequestId { get; }

    public string CommentId { get; }

    public string Text { get; }
}
