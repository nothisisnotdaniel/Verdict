using System.Globalization;
using System.Text.Json;
using Verdict.Core.Identity;

namespace Verdict.Core.Messages;

/// <summary>Reads one JSON object strictly, as <see cref="SignedVerdicts"/> does (messages, records and the desktop
/// files): it must hold exactly the named
/// properties, each once, with the expected type; anything else throws <see cref="IdentityException"/> with the
/// reader's one fixed text (never peer text).</summary>
public sealed class StrictJson
{
    /// <summary>The deepest nesting any Verdict message or record has (a past round's verdict in
    /// <c>requests.json</c>: 8 levels), with room for two more.</summary>
    public const int MaxDepth = 10;

    private readonly Dictionary<string, JsonElement> values;
    private readonly string error;

    private StrictJson(Dictionary<string, JsonElement> values, string error)
    {
        this.values = values;
        this.error = error;
    }

    /// <summary>Parses <paramref name="bytes"/> as UTF-8 JSON and runs <paramref name="read"/> on its root; a JSON,
    /// format or argument error becomes <see cref="IdentityException"/> with <paramref name="error"/>.</summary>
    public static T Parse<T>(byte[] bytes, string error, Func<JsonElement, T> read)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = MaxDepth });
            return read(document.RootElement);
        }
        catch (JsonException)
        {
            throw new IdentityException(error);
        }
        catch (ArgumentException)
        {
            throw new IdentityException(error);
        }
        catch (FormatException)
        {
            throw new IdentityException(error);
        }
        catch (InvalidOperationException)
        {
            throw new IdentityException(error);
        }
    }

    /// <summary>The object's properties; refuses another kind of value, a missing, unknown or duplicate
    /// property.</summary>
    public static StrictJson Object(JsonElement element, string error, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new IdentityException(error);
        }

        Dictionary<string, JsonElement> values = new(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!names.Contains(property.Name, StringComparer.Ordinal) || !values.TryAdd(property.Name, property.Value))
            {
                throw new IdentityException(error);
            }
        }

        if (values.Count != names.Length)
        {
            throw new IdentityException(error);
        }

        return new StrictJson(values, error);
    }

    /// <summary>True for 1 to 64 characters of base64url (A-Z, a-z, 0-9, '-', '_'): request and comment
    /// ids.</summary>
    public static bool IsId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 64)
        {
            return false;
        }

        foreach (char c in id)
        {
            if (!(c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_'))
            {
                return false;
            }
        }

        return true;
    }

    public static void WriteTime(Utf8JsonWriter writer, string name, DateTimeOffset? at)
    {
        if (at is { } value)
        {
            writer.WriteString(name, value.ToString("O", CultureInfo.InvariantCulture));
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    public static void WriteStringOrNull(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
        }
        else
        {
            writer.WriteString(name, value);
        }
    }

    public static void WriteStrings(Utf8JsonWriter writer, string name, IEnumerable<string> texts)
    {
        writer.WriteStartArray(name);
        foreach (string text in texts)
        {
            writer.WriteStringValue(text);
        }

        writer.WriteEndArray();
    }

    public JsonElement Value(string name)
    {
        return values[name];
    }

    public string String(string name)
    {
        JsonElement value = values[name];
        if (value.ValueKind != JsonValueKind.String)
        {
            throw new IdentityException(error);
        }

        return value.GetString()!;
    }

    public string? StringOrNull(string name)
    {
        return values[name].ValueKind == JsonValueKind.Null ? null : String(name);
    }

    /// <summary>A request or comment id (<see cref="IsId"/>).</summary>
    public string Id(string name)
    {
        string id = String(name);
        if (!IsId(id))
        {
            throw new IdentityException(error);
        }

        return id;
    }

    public long Long(string name)
    {
        JsonElement value = values[name];
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out long number))
        {
            throw new IdentityException(error);
        }

        return number;
    }

    public bool Bool(string name)
    {
        JsonElement value = values[name];
        if (value.ValueKind != JsonValueKind.True && value.ValueKind != JsonValueKind.False)
        {
            throw new IdentityException(error);
        }

        return value.GetBoolean();
    }

    public int Int(string name)
    {
        return IntOrNull(name) ?? throw new IdentityException(error);
    }

    public int? IntOrNull(string name)
    {
        JsonElement value = values[name];
        if (value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int number))
        {
            throw new IdentityException(error);
        }

        return number;
    }

    public DateTimeOffset Time(string name)
    {
        return TimeOrNull(name) ?? throw new IdentityException(error);
    }

    public DateTimeOffset? TimeOrNull(string name)
    {
        JsonElement value = values[name];
        if (value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String || !value.TryGetDateTimeOffset(out DateTimeOffset at))
        {
            throw new IdentityException(error);
        }

        return at;
    }

    /// <summary>An enum value written as its exact name (never a number).</summary>
    public TEnum Enum<TEnum>(string name)
        where TEnum : struct, Enum
    {
        string text = String(name);
        if (!System.Enum.GetNames<TEnum>().Contains(text, StringComparer.Ordinal))
        {
            throw new IdentityException(error);
        }

        return System.Enum.Parse<TEnum>(text);
    }

    public IReadOnlyList<JsonElement> Array(string name)
    {
        JsonElement value = values[name];
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new IdentityException(error);
        }

        return value.EnumerateArray().ToList();
    }

    public IReadOnlyList<string> Strings(string name)
    {
        List<string> texts = [];
        foreach (JsonElement item in Array(name))
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw new IdentityException(error);
            }

            texts.Add(item.GetString()!);
        }

        return texts;
    }

    public IReadOnlyList<ParticipantId> Participants(string name)
    {
        return Strings(name).Select(Participant).ToList();
    }

    public ParticipantId Participant(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new IdentityException(error);
        }

        return new ParticipantId(text);
    }

    public ParticipantId ParticipantOf(string name)
    {
        return Participant(String(name));
    }
}
