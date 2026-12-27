using System.Text;
using System.Text.Json;

namespace Verdict.Core.Identity;

/// <summary>Verdicts that arrive as signed messages (kind <c>verdict</c>). The payload is UTF-8 JSON
/// <c>{"requestId":"…","round":N,"optionId":"…","reason":"…"|null}</c> and names no decider: the decider is the key
/// that signed the message. The round binds the verdict to one decision round, so a delayed or replayed verdict of an
/// earlier round cannot decide a reopened request.</summary>
public static class SignedVerdicts
{
    public const string Kind = "verdict";

    public const string OtherRound = "The verdict is for another round.";

    private const string Invalid = "The verdict payload is not valid.";

    /// <summary>The payload bytes of a verdict.</summary>
    public static byte[] Payload(string requestId, int round, string optionId, string? reason)
    {
        ArgumentNullException.ThrowIfNull(requestId);
        ArgumentNullException.ThrowIfNull(optionId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(round);
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("requestId", requestId);
            writer.WriteNumber("round", round);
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
    /// <see cref="IdentityException"/>; another request id, another round (<see cref="OtherRound"/>), or any refusal
    /// of the request (for example a sender who is not a decider), throws <see cref="DecisionException"/>. Nothing
    /// changes when it throws.</summary>
    public static void Apply(DecisionRequest request, OpenedMessage opened)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(opened);
        if (!string.Equals(opened.Kind, Kind, StringComparison.Ordinal))
        {
            throw new IdentityException("The message is not a verdict.");
        }

        (string requestId, int round, string optionId, string? reason) = Read(opened.Payload);
        if (!string.Equals(requestId, request.Id, StringComparison.Ordinal))
        {
            throw new DecisionException("The verdict is for another request.");
        }

        if (round != request.Round)
        {
            throw new DecisionException(OtherRound);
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

    /// <summary>The round a verdict message names. A wrong kind or payload throws
    /// <see cref="IdentityException"/>.</summary>
    public static int RoundOf(OpenedMessage opened)
    {
        ArgumentNullException.ThrowIfNull(opened);
        if (!string.Equals(opened.Kind, Kind, StringComparison.Ordinal))
        {
            throw new IdentityException("The message is not a verdict.");
        }

        return Read(opened.Payload).Round;
    }

    /// <summary>The option id a verdict message names, so the asker can tell an identical repeat from a changed
    /// verdict. A wrong kind or payload throws <see cref="IdentityException"/>.</summary>
    public static string OptionIdOf(OpenedMessage opened)
    {
        ArgumentNullException.ThrowIfNull(opened);
        if (!string.Equals(opened.Kind, Kind, StringComparison.Ordinal))
        {
            throw new IdentityException("The message is not a verdict.");
        }

        return Read(opened.Payload).OptionId;
    }

    private static (string RequestId, int Round, string OptionId, string? Reason) Read(byte[] payload)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 2 });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new IdentityException(Invalid);
            }

            string? requestId = null;
            string? optionId = null;
            string? reason = null;
            int round = 0;
            HashSet<string> seen = new(StringComparer.Ordinal);
            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                {
                    throw new IdentityException(Invalid);
                }

                JsonValueKind value = property.Value.ValueKind;
                switch (property.Name)
                {
                    case "requestId" when value == JsonValueKind.String:
                        requestId = property.Value.GetString();
                        break;
                    case "round" when value == JsonValueKind.Number:
                        if (!property.Value.TryGetInt32(out round) || round < 1)
                        {
                            throw new IdentityException(Invalid);
                        }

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
                        throw new IdentityException(Invalid);
                }
            }

            if (seen.Count != 4 || requestId is null || optionId is null || round < 1)
            {
                throw new IdentityException(Invalid);
            }

            return (requestId, round, optionId, reason);
        }
        catch (JsonException)
        {
            throw new IdentityException(Invalid);
        }
        catch (ArgumentException)
        {
            throw new IdentityException(Invalid);
        }
    }
}
