using System.Text.Json;
using Verdict.Core.Identity;

namespace Verdict.Core.Messages;

/// <summary>The asker's one reminder to a decider who has not answered (kind <c>reminder</c>, docs/messages.md):
/// UTF-8 JSON <c>{"requestId"}</c>. It carries no text; the decider shows a fixed note.</summary>
public static class ReminderMessages
{
    public const string Kind = "reminder";

    public const string Error = "The reminder payload is not valid.";

    public static byte[] Payload(string requestId)
    {
        ArgumentNullException.ThrowIfNull(requestId);
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("requestId", requestId);
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>Reads a reminder payload; any other shape throws <see cref="IdentityException"/>
    /// (<see cref="Error"/>).</summary>
    public static ReminderPayload Read(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return StrictJson.Parse(payload, Error, root =>
        {
            StrictJson json = StrictJson.Object(root, Error, "requestId");
            return new ReminderPayload(json.Id("requestId"));
        });
    }
}

/// <summary>A read reminder payload.</summary>
public sealed class ReminderPayload
{
    public ReminderPayload(string requestId)
    {
        RequestId = requestId;
    }

    public string RequestId { get; }
}
