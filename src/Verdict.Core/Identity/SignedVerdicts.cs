using System.Text;
using System.Text.Json;

namespace Verdict.Core.Identity;

/// <summary>Verdicts that arrive as signed messages (kind <c>verdict</c>). The payload is UTF-8 JSON
/// <c>{"requestId":"…","optionId":"…","reason":"…"|null}</c> and names no decider: the decider is the key that
/// signed the message.</summary>
public static class SignedVerdicts
{
    public const string Kind = "verdict";

    /// <summary>The payload bytes of a verdict.</summary>
    public static byte[] Payload(string requestId, string optionId, string? reason)
    {
        ArgumentNullException.ThrowIfNull(requestId);
        ArgumentNullException.ThrowIfNull(optionId);
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("requestId", requestId);
            writer.WriteString("optionId", optionId);
            if (reason is null)
            {
                writer.WriteNull("reason");
            }
            else
            {
                writer.WriteString("reason", reason);
            }

            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>Records the verdict of an opened message on <paramref name="request"/> under
    /// <see cref="ParticipantId.FromSigningKey"/> of its sender. A wrong kind or payload throws
    /// <see cref="IdentityException"/>; another request id, or any refusal of the request (for example a sender
    /// who is not a decider), throws <see cref="DecisionException"/>. Nothing changes when it throws.</summary>
    public static void Apply(DecisionRequest request, OpenedMessage opened)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(opened);
        if (!string.Equals(opened.Kind, Kind, StringComparison.Ordinal))
        {
            throw new IdentityException("The message is not a verdict.");
        }

        (string requestId, string optionId, string? reason) = Read(opened.Payload);
        if (!string.Equals(requestId, request.Id, StringComparison.Ordinal))
        {
            throw new DecisionException("The verdict is for another request.");
        }

        request.GiveVerdict(ParticipantId.FromSigningKey(opened.Sender.SigningKey), optionId, reason);
    }

    /// <summary>The request id a verdict message names, so the asker can find the request before
    /// <see cref="Apply"/>. A wrong kind or payload throws <see cref="IdentityException"/>.</summary>
    public static string RequestIdOf(OpenedMessage opened)
    {
        ArgumentNullException.ThrowIfNull(opened);
        if (!string.Equals(opened.Kind, Kind, StringComparison.Ordinal))
        {
            throw new IdentityException("The message is not a verdict.");
        }

        return Read(opened.Payload).RequestId;
    }

    /// <summary>The option id and reason a verdict message names (the asker drops a replayed verdict that repeats
    /// the decider's current one). A wrong kind or payload throws <see cref="IdentityException"/>.</summary>
    public static (string OptionId, string? Reason) ChoiceOf(OpenedMessage opened)
    {
        ArgumentNullException.ThrowIfNull(opened);
        if (!string.Equals(opened.Kind, Kind, StringComparison.Ordinal))
        {
            throw new IdentityException("The message is not a verdict.");
        }

        (string _, string optionId, string? reason) = Read(opened.Payload);
        return (optionId, reason);
    }

    private static (string RequestId, string OptionId, string? Reason) Read(byte[] payload)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 2 });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new IdentityException("The verdict payload is not valid.");
            }

            string? requestId = null;
            string? optionId = null;
            string? reason = null;
            HashSet<string> seen = new(StringComparer.Ordinal);
            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                {
                    throw new IdentityException("The verdict payload is not valid.");
                }

                JsonValueKind value = property.Value.ValueKind;
                switch (property.Name)
                {
                    case "requestId" when value == JsonValueKind.String:
                        requestId = property.Value.GetString();
                        break;
                    case "optionId" when value == JsonValueKind.String:
                        optionId = property.Value.GetString();
                        break;
                    case "reason" when value == JsonValueKind.String:
                        reason = property.Value.GetString();
                        break;
                    case "reason" when value == JsonValueKind.Null:
                        break;
                    default:
                        throw new IdentityException("The verdict payload is not valid.");
                }
            }

            if (seen.Count != 3 || requestId is null || optionId is null)
            {
                throw new IdentityException("The verdict payload is not valid.");
            }

            return (requestId, optionId, reason);
        }
        catch (JsonException)
        {
            throw new IdentityException("The verdict payload is not valid.");
        }
        catch (ArgumentException)
        {
            throw new IdentityException("The verdict payload is not valid.");
        }
    }
}
