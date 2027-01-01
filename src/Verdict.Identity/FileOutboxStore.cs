using System.Buffers.Text;
using System.Text.Json;
using Verdict.Core.Identity;
using Verdict.Core.Messages;
using Verdict.Core.Relay;
using Verdict.Native;

namespace Verdict.Identity;

/// <summary>The durable <see cref="IOutboxStore"/>: every item in <c>outbox.json</c> in the data folder
/// (docs/relay.md, docs/desktop.md), read when created and again when another program changed it, and written after
/// every change like <c>peers.json</c> (<see cref="JsonFile"/>), always on top of what is on disk. An item keeps its
/// blob only while it is not yet delivered; a delivered or failed item keeps its state for the Sent page but drops
/// the blob. Thread-safe.</summary>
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
    private readonly Lock gate = new();

    /// <summary>Items whose new state is not on disk yet, by id.</summary>
    private readonly Dictionary<string, OutboxItem> unsaved = new(StringComparer.Ordinal);

    private List<OutboxItem> items = [];

    /// <summary>Loads <c>outbox.json</c> from <paramref name="folder"/> (none yet: empty). Throws
    /// <see cref="IdentityException"/> for a file that is not valid or not a regular owner-only file.</summary>
    public FileOutboxStore(string folder)
        : this(folder, NativeFile.EffectiveUser(), NativePlatform.Current)
    {
    }

    internal FileOutboxStore(string folder, uint? owner, NativePlatform platform)
    {
        file = new JsonFile(folder, FileName, "The outbox file", MaxFileBytes, owner, platform);
        file.Load(bytes => items = bytes is null ? [] : Parse(bytes));
    }

    /// <summary>Every item, oldest first, as this store last read or wrote them.</summary>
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

    /// <summary>The cheap check for a change by another program (size and write time).</summary>
    public bool LooksChanged
    {
        get
        {
            lock (gate)
            {
                return file.LooksChanged;
            }
        }
    }

    /// <summary>Reads the file again when its bytes differ from those last read or written; returns whether they
    /// did. Throws <see cref="IdentityException"/> for a file that is not valid or not safe, and "The outbox file is
    /// gone." when there was a file and is none now; the items in memory stay then.</summary>
    public bool LoadIfChanged()
    {
        lock (gate)
        {
            return file.LoadIfChanged(bytes => items = WithUnsaved(Parse(bytes!)));
        }
    }

    public void Add(OutboxItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        AddRange([item]);
    }

    /// <summary>Adds several items to those on disk with one write; none is added when the write fails.</summary>
    public void AddRange(IReadOnlyList<OutboxItem> added)
    {
        using IdentityLock held = file.Lock();
        AddRange(held, added);
    }

    /// <summary>As <see cref="AddRange(IReadOnlyList{OutboxItem})"/>, with the identity lock of the folder already
    /// taken.</summary>
    public void AddRange(PeerStore.PeerLock held, IReadOnlyList<OutboxItem> added)
    {
        AddRange(file.LockOf(held), added);
    }

    private void AddRange(IdentityLock held, IReadOnlyList<OutboxItem> added)
    {
        ArgumentNullException.ThrowIfNull(added);
        lock (gate)
        {
            LoadIfChanged();
            if (added.Any(item => items.Any(existing => existing.Id == item.Id))
                || added.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != added.Count)
            {
                throw new ArgumentException("An outbox item with this id exists.", nameof(added));
            }

            Save(held, [.. items, .. added]);
        }
    }

    /// <summary>Adds those of <paramref name="wanted"/> that are not in the file yet.</summary>
    internal void AddMissing(IdentityLock held, IReadOnlyList<OutboxItem> wanted)
    {
        lock (gate)
        {
            LoadIfChanged();
            List<OutboxItem> missing = wanted.Where(item => items.All(existing => existing.Id != item.Id)).ToList();
            if (missing.Count > 0)
            {
                Save(held, [.. items, .. missing]);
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

    /// <summary>The items to send now, read from disk: another program may have added or sent some.</summary>
    public IReadOnlyList<OutboxItem> Due(DateTimeOffset now)
    {
        lock (gate)
        {
            LoadIfChanged();
            return items
                .Where(item => item.State == OutboxState.NotYetDelivered && item.NextAttemptAt <= now)
                .OrderBy(item => item.CreatedAt)
                .ToList();
        }
    }

    /// <summary>Saves the new state of <paramref name="item"/> next to what other programs saved. When that fails,
    /// this store still remembers the state and saves it with its next write, so a delivered item is not sent
    /// again.</summary>
    public void Update(OutboxItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        Remember(item);
        using IdentityLock held = file.Lock();
        SaveUnsaved(held);
    }

    /// <summary>True while a state given to <see cref="Remember"/> is not saved yet.</summary>
    public bool HasUnsaved
    {
        get
        {
            lock (gate)
            {
                return unsaved.Count > 0;
            }
        }
    }

    /// <summary>Saves the states given to <see cref="Remember"/>, with the identity lock of the folder already taken;
    /// nothing is written when there are none.</summary>
    public void SaveRemembered(PeerStore.PeerLock held)
    {
        IdentityLock taken = file.LockOf(held);
        if (HasUnsaved)
        {
            SaveUnsaved(taken);
        }
    }

    /// <summary>Notes the new state of <paramref name="item"/>, to be saved by the next write.</summary>
    public void Remember(OutboxItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        lock (gate)
        {
            unsaved[item.Id] = item;
            items = WithUnsaved(items);
        }
    }

    private void SaveUnsaved(IdentityLock held)
    {
        lock (gate)
        {
            LoadIfChanged();
            Save(held, items);
        }
    }

    /// <summary><paramref name="read"/> with the remembered states, except where another program has finished the
    /// item: a delivered one stays delivered, and a refused one is not tried again.</summary>
    private List<OutboxItem> WithUnsaved(List<OutboxItem> read)
    {
        return read
            .Select(item => unsaved.TryGetValue(item.Id, out OutboxItem? mine) && !IsFinal(item, mine) ? mine : item)
            .ToList();
    }

    private static bool IsFinal(OutboxItem saved, OutboxItem mine)
    {
        return saved.State == OutboxState.Delivered
            || (saved.State == OutboxState.Failed && mine.State == OutboxState.NotYetDelivered);
    }

    /// <summary>Writes <paramref name="next"/>; the items in memory change only when that worked.</summary>
    private void Save(IdentityLock held, List<OutboxItem> next)
    {
        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            WriteItems(writer, next);
            writer.WriteEndObject();
        }

        file.Write(held, buffer.ToArray());
        items = next;
        unsaved.Clear();
    }

    /// <summary>Writes the property <c>items</c>, as <c>outbox.json</c> and <c>commit.json</c> hold it.</summary>
    internal static void WriteItems(Utf8JsonWriter writer, IReadOnlyList<OutboxItem> items)
    {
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

                return ReadItems(json, error);
            });
        }
        catch (IdentityException)
        {
            throw new IdentityException(error);
        }
    }

    /// <summary>Reads the property <c>items</c>; a value that is not valid throws <see cref="IdentityException"/>.
    /// </summary>
    internal static List<OutboxItem> ReadItems(StrictJson json, string error)
    {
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
    }
}
