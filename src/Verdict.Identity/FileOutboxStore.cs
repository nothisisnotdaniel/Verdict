using System.Buffers.Text;
using System.Text.Json;
using Verdict.Core.Identity;
using Verdict.Core.Messages;
using Verdict.Core.Relay;
using Verdict.Native;

namespace Verdict.Identity;

/// <summary>The durable <see cref="IOutboxStore"/>: every item in <c>outbox.json</c> in the data folder
/// (docs/relay.md, docs/desktop.md), read once when created and written after every change like <c>peers.json</c>
/// (<see cref="JsonFile"/>). An item keeps its blob only while it is not yet delivered; a delivered or failed item
/// keeps its state for the Sent page but drops the blob. Thread-safe.</summary>
public sealed class FileOutboxStore : IOutboxStore
{
    public const string FileName = "outbox.json";

    /// <summary>Room for about a thousand undelivered full-size blobs.</summary>
    private const long MaxFileBytes = 96L * 1024 * 1024;

    private static readonly string[] ItemNames =
    [
        "id", "recipient", "blob", "createdAt", "state", "attempts", "nextAttemptAt", "lastStatusCode", "messageId",
    ];

    private readonly JsonFile file;
    private readonly List<OutboxItem> items = [];
    private readonly Lock gate = new();

    /// <summary>Loads <c>outbox.json</c> from <paramref name="folder"/> (none yet: empty). Throws
    /// <see cref="IdentityException"/> for a file that is not valid or not a regular owner-only file.</summary>
    public FileOutboxStore(string folder)
        : this(folder, NativeFile.EffectiveUser(), NativePlatform.Current)
    {
    }

    internal FileOutboxStore(string folder, uint? owner, NativePlatform platform)
    {
        file = new JsonFile(folder, FileName, "The outbox file", MaxFileBytes, owner, platform);
        byte[]? bytes = file.ReadOrNull();
        if (bytes is not null)
        {
            items.AddRange(Parse(bytes));
        }
    }

    /// <summary>Every item, oldest first.</summary>
    public IReadOnlyList<OutboxItem> Items
    {
        get
        {
            lock (gate)
            {
                return items.ToList();
            }
        }
    }

    public void Add(OutboxItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        lock (gate)
        {
            if (items.Any(existing => existing.Id == item.Id))
            {
                throw new ArgumentException("An outbox item with this id exists.", nameof(item));
            }

            items.Add(item);
            try
            {
                Save();
            }
            catch
            {
                items.Remove(item);
                throw;
            }
        }
    }

    /// <summary>Adds several items with one write; none is added when the write fails.</summary>
    public void AddRange(IReadOnlyList<OutboxItem> added)
    {
        ArgumentNullException.ThrowIfNull(added);
        lock (gate)
        {
            if (added.Any(item => items.Any(existing => existing.Id == item.Id))
                || added.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != added.Count)
            {
                throw new ArgumentException("An outbox item with this id exists.", nameof(added));
            }

            items.AddRange(added);
            try
            {
                Save();
            }
            catch
            {
                items.RemoveRange(items.Count - added.Count, added.Count);
                throw;
            }
        }
    }

    public OutboxItem? Find(string id)
    {
        lock (gate)
        {
            return items.FirstOrDefault(item => item.Id == id);
        }
    }

    public IReadOnlyList<OutboxItem> Due(DateTimeOffset now)
    {
        lock (gate)
        {
            return items
                .Where(item => item.State == OutboxState.NotYetDelivered && item.NextAttemptAt <= now)
                .OrderBy(item => item.CreatedAt)
                .ToList();
        }
    }

    public void Update(OutboxItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        lock (gate)
        {
            Save();
        }
    }

    private void Save()
    {
        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteStartArray("items");
            foreach (OutboxItem item in items)
            {
                writer.WriteStartObject();
                writer.WriteString("id", item.Id);
                writer.WriteString("recipient", Base64Url.EncodeToString(item.RecipientKey));
                if (item.State == OutboxState.NotYetDelivered)
                {
                    writer.WriteBase64String("blob", item.Blob);
                }
                else
                {
                    writer.WriteNull("blob");
                }

                StrictJson.WriteTime(writer, "createdAt", item.CreatedAt);
                writer.WriteString("state", item.State.ToString());
                writer.WriteNumber("attempts", item.Attempts);
                StrictJson.WriteTime(writer, "nextAttemptAt", item.NextAttemptAt);
                if (item.LastStatusCode is { } status)
                {
                    writer.WriteNumber("lastStatusCode", status);
                }
                else
                {
                    writer.WriteNull("lastStatusCode");
                }

                StrictJson.WriteStringOrNull(writer, "messageId", item.MessageId);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        file.Write(buffer.ToArray());
    }

    private List<OutboxItem> Parse(byte[] bytes)
    {
        string error = file.Invalid;
        try
        {
            return StrictJson.Parse(bytes, error, root =>
            {
                StrictJson json = StrictJson.Object(root, error, "version", "items");
                if (json.Long("version") != 1)
                {
                    throw new IdentityException(error);
                }

                List<OutboxItem> read = [];
                foreach (JsonElement element in json.Array("items"))
                {
                    StrictJson item = StrictJson.Object(element, error, ItemNames);
                    OutboxState state = item.Enum<OutboxState>("state");
                    byte[] recipient = Base64Url.DecodeFromChars(item.String("recipient"));
                    JsonElement blobValue = item.Value("blob");
                    byte[] blob = blobValue.ValueKind == JsonValueKind.Null ? [] : blobValue.GetBytesFromBase64();
                    string id = item.String("id");
                    int attempts = (int)Math.Clamp(item.Long("attempts"), int.MinValue, int.MaxValue);
                    if (recipient.Length != 32
                        || string.IsNullOrEmpty(id)
                        || attempts < 0
                        || (state == OutboxState.NotYetDelivered) == (blob.Length == 0)
                        || read.Any(known => known.Id == id))
                    {
                        throw new IdentityException(error);
                    }

                    read.Add(OutboxItem.Restore(
                        id,
                        recipient,
                        blob,
                        item.Time("createdAt"),
                        state,
                        attempts,
                        item.Time("nextAttemptAt"),
                        item.IntOrNull("lastStatusCode"),
                        item.StringOrNull("messageId")));
                }

                return read;
            });
        }
        catch (IdentityException)
        {
            throw new IdentityException(error);
        }
    }
}
