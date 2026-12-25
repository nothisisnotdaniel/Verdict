using System.Text.Json;
using Verdict.Core.Identity;

namespace Verdict.Core.Messages;

/// <summary>The proposer's notice that it dropped a participant's suggestion or comment because the participant was
/// at the cap on that request (kind <c>cap-refusal</c>, job 996, docs/messages.md): UTF-8 JSON
/// <c>{"requestId","item","itemId"}</c>, with <c>item</c> <c>suggestion</c> or <c>comment</c> and
/// <c>itemId</c> the dropped id. It carries ids only and no text.</summary>
public static class CapRefusalMessages
{
    public const string Kind = "cap-refusal";

    public const string Error = "The cap refusal payload is not valid.";

    /// <summary>The <c>item</c> of a dropped suggestion.</summary>
    public const string Suggestion = "suggestion";

    /// <summary>The <c>item</c> of a dropped comment.</summary>
    public const string Comment = "comment";

    public static byte[] Payload(string requestId, string item, string itemId)
    {
        ArgumentNullException.ThrowIfNull(requestId);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(itemId);
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("requestId", requestId);
            writer.WriteString("item", item);
            writer.WriteString("itemId", itemId);
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>Reads a cap refusal payload; any other shape, another item name or a bad id throws
    /// <see cref="IdentityException"/> (<see cref="Error"/>).</summary>
    public static CapRefusalPayload Read(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return StrictJson.Parse(payload, Error, root =>
        {
            StrictJson json = StrictJson.Object(root, Error, "requestId", "item", "itemId");
            string item = json.String("item");
            if (!string.Equals(item, Suggestion, StringComparison.Ordinal)
                && !string.Equals(item, Comment, StringComparison.Ordinal))
            {
                throw new IdentityException(Error);
            }

            return new CapRefusalPayload(json.Id("requestId"), item, json.Id("itemId"));
        });
    }
}

/// <summary>A read cap refusal payload.</summary>
public sealed class CapRefusalPayload
{
    public CapRefusalPayload(string requestId, string item, string itemId)
    {
        RequestId = requestId;
        Item = item;
        ItemId = itemId;
    }

    public string RequestId { get; }

    /// <summary><see cref="CapRefusalMessages.Suggestion"/> or <see cref="CapRefusalMessages.Comment"/>.</summary>
    public string Item { get; }

    public string ItemId { get; }

    /// <summary>True for a dropped suggestion, false for a dropped comment.</summary>
    public bool IsSuggestion => string.Equals(Item, CapRefusalMessages.Suggestion, StringComparison.Ordinal);
}
