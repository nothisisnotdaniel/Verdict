using System.Text.Json;
using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Core.Messages;
using Verdict.Native;

namespace Verdict.Identity;

/// <summary>Keeps every <see cref="StoredRequest"/> in <c>requests.json</c> in the data folder (docs/desktop.md):
/// <c>{"version":7,"requests":[{"record":{…},"at","revision","commentIds","answered","ownVerdict","deliveries",
/// "reminded","reopened","droppedComments":[{"commentId","at"}]}]}</c>, the record as <see cref="RequestRecords"/>
/// writes it; read and written like <c>peers.json</c> (<see cref="JsonFile"/>). A version 6 file (no
/// <c>droppedComments</c>, job 996) loads with no dropped comments; a version 5 file (records without
/// <c>suggestions</c> and <c>argumentsChangedAt</c>, job 826) loads with no suggestions and arguments not changed; a
/// version 4 file (no <c>reopened</c>) loads with no reopen time; a
/// version 3 file (records without <c>round</c>, <c>pastRounds</c> and <c>supersedes</c>) loads as round 1, no past
/// rounds, superseding nothing; a version 2 file (records also without <c>contextSource</c>) loads with no source as
/// well; a version 1 file (no <c>reminded</c>, records also without <c>escalatedAt</c> and <c>decidedByAsker</c>)
/// loads with no reminder, not escalated and not decided by the asker as well. The first save after such a load
/// first keeps a copy of the older file, as it is, in <see cref="CopyFileName"/> (<c>requests.v6.json</c>,
/// <c>requests.v5.json</c>, <c>requests.v4.json</c>, <c>requests.v3.json</c>, <c>requests.v2.json</c> or
/// <c>requests.v1.json</c>, owner-only); an existing copy is never overwritten. Load checks the shape only; the
/// desktop checks each record with <c>DecisionRequest.FromRecord</c>.</summary>
public sealed class RequestStore
{
    public const string FileName = "requests.json";

    private const long MaxFileBytes = 64L * 1024 * 1024;

    public const int Version = 7;

    private static readonly string[] Names =
    [
        "record", "at", "revision", "commentIds", "answered", "ownVerdict", "deliveries", "reminded", "reopened",
        "droppedComments",
    ];

    /// <summary>The keys of a version 5 or 6 entry: no <c>droppedComments</c>.</summary>
    private static readonly string[] Version6Names = Names[..^1];

    /// <summary>The keys of a version 2, 3 or 4 entry: no <c>reopened</c>.</summary>
    private static readonly string[] Version4Names = Names[..^2];

    /// <summary>The keys of a version 1 entry: no <c>reminded</c> and no <c>reopened</c>.</summary>
    private static readonly string[] Version1Names = Names[..^3];

    private readonly JsonFile file;
    private readonly string folder;

    /// <summary>The version of the older file the last load read (1 to 6), until a save keeps its copy.</summary>
    private int? olderVersion;

    /// <summary>Called with the file name before <c>requests.json</c> or a copy of it is written (tests let it
    /// throw to stand for a disk that refuses the write).</summary>
    internal Action<string>? BeforeWrite { get; set; }

    public RequestStore(string folder)
        : this(folder, NativeFile.EffectiveUser(), NativePlatform.Current)
    {
    }

    /// <param name="owner">The uid that must own the folder and file (tests pass another one); null on
    /// Windows.</param>
    internal RequestStore(string folder, uint? owner, NativePlatform platform)
    {
        file = new JsonFile(folder, FileName, "The request file", MaxFileBytes, owner, platform);
        this.folder = folder;
    }

    /// <summary>The name of the one-time copy of a <paramref name="version"/> file kept before it is first saved as
    /// the current version: <c>requests.v&lt;version&gt;.json</c>.</summary>
    public static string CopyFileName(int version)
    {
        return "requests.v" + version.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".json";
    }

    /// <summary>Every stored request in the saved order; none when there is no file. Throws
    /// <see cref="IdentityException"/> for a file that is not valid or not a regular owner-only file.</summary>
    public IReadOnlyList<StoredRequest> Load()
    {
        IReadOnlyList<StoredRequest> loaded = [];
        file.Load(bytes =>
        {
            if (bytes is null)
            {
                olderVersion = null;
            }
            else
            {
                loaded = Parse(bytes);
            }
        });
        return loaded;
    }

    /// <summary>Null when the bytes of the file equal those this store last loaded or saved; otherwise every stored
    /// request as it is on disk now. Throws as <see cref="Load"/> does, and <see cref="IdentityException"/> "The
    /// request file is gone." when there was a file and is none now (never an empty list).</summary>
    public IReadOnlyList<StoredRequest>? LoadIfChanged()
    {
        IReadOnlyList<StoredRequest>? loaded = null;
        file.LoadIfChanged(bytes => loaded = Parse(bytes!));
        return loaded;
    }

    /// <summary>Makes the next <see cref="LoadIfChanged"/> read the file as new, for a caller that refused what it
    /// loaded.</summary>
    public void Forget()
    {
        file.Forget();
    }

    /// <summary>The cheap check for a change by another program (size and write time).</summary>
    public bool LooksChanged => file.LooksChanged;

    /// <summary>The bytes on disk now, or null when there is no file.</summary>
    internal byte[]? CurrentBytes()
    {
        return file.ReadOrNull();
    }

    /// <summary>True when the file holds a request that only someone with contacts has: one that is not a draft, or
    /// that names a decider or a consulted person. False when there is no file. It changes neither the folder nor what
    /// this store knows of the file, and throws as <see cref="Load"/> does.</summary>
    internal bool PeekNamesContacts()
    {
        byte[]? bytes = file.PeekOrNull();
        int? older = olderVersion;
        try
        {
            return bytes is not null && Parse(bytes).Any(request =>
                request.Record.Status != RequestStatus.Draft
                || request.Record.Deciders.Count > 0
                || request.Record.Consulted.Count > 0);
        }
        finally
        {
            olderVersion = older;
        }
    }

    private IReadOnlyList<StoredRequest> Parse(byte[] bytes)
    {
        string error = file.Invalid;
        long loaded = Version;
        IReadOnlyList<StoredRequest> result;
        try
        {
            result = StrictJson.Parse(bytes, error, root =>
            {
                StrictJson json = StrictJson.Object(root, error, "version", "requests");
                long version = json.Long("version");
                if (version is < 1 or > Version)
                {
                    throw new IdentityException(error);
                }

                loaded = version;

                List<StoredRequest> requests = [];
                foreach (JsonElement element in json.Array("requests"))
                {
                    requests.Add(Read(element, error, (int)version));
                }

                return requests;
            });
        }
        catch (IdentityException)
        {
            throw new IdentityException(error);
        }

        olderVersion = loaded < Version ? (int)loaded : null;
        return result;
    }

    /// <summary>Writes every request; throws <see cref="IdentityException"/> when the file cannot be written or is
    /// over the 64 MiB file cap, and <see cref="RequestCopyException"/> when the copy of an older file cannot be
    /// written (the file is then not touched).</summary>
    public void Save(IReadOnlyList<StoredRequest> requests)
    {
        SaveLocked(requests, null);
    }

    /// <summary>Writes every request only when the saved file is at most <paramref name="maxBytes"/> (a budget below
    /// the 64 MiB file cap, docs/desktop.md); otherwise throws <see cref="RequestFileFullException"/> before anything
    /// is written (no copy kept, no temporary file), leaving the file as it was. A limit at or above the file cap
    /// counts as the cap, so a file over it throws <see cref="RequestFileFullException"/> here as well.</summary>
    public void Save(IReadOnlyList<StoredRequest> requests, long maxBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
        SaveLocked(requests, Math.Min(maxBytes, MaxFileBytes));
    }

    private void SaveLocked(IReadOnlyList<StoredRequest> requests, long? maxBytes)
    {
        byte[] bytes = Serialize(requests, maxBytes);
        using IdentityLock held = file.Lock();
        Write(held, bytes);
    }

    /// <summary>The bytes of a file with <paramref name="requests"/>; over <paramref name="maxBytes"/> it throws
    /// <see cref="RequestFileFullException"/>.</summary>
    internal static byte[] Serialize(IReadOnlyList<StoredRequest> requests, long? maxBytes)
    {
        byte[] bytes = Serialize(requests);
        if (maxBytes is long limit && bytes.Length > Math.Min(limit, MaxFileBytes))
        {
            throw new RequestFileFullException();
        }

        return bytes;
    }

    /// <summary>Writes what <see cref="Serialize(IReadOnlyList{StoredRequest}, long?)"/> returned, after the one-time
    /// copy of an older file.</summary>
    internal void Write(IdentityLock held, byte[] bytes)
    {
        file.CheckSize(bytes);
        if (olderVersion is int older)
        {
            KeepCopy(held, older);
        }

        BeforeWrite?.Invoke(FileName);
        file.Write(held, bytes);
        olderVersion = null;
    }

    /// <summary>Puts back <paramref name="bytes"/> (null: no file) after a commit that failed half-way.</summary>
    internal void Restore(IdentityLock held, byte[]? bytes)
    {
        if (bytes is null)
        {
            file.Delete();
        }
        else
        {
            file.Write(held, bytes);
        }
    }

    private static byte[] Serialize(IReadOnlyList<StoredRequest> requests)
    {
        ArgumentNullException.ThrowIfNull(requests);
        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", Version);
            writer.WriteStartArray("requests");
            foreach (StoredRequest request in requests)
            {
                WriteEntry(writer, request);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }

    /// <summary>The bytes <paramref name="request"/> takes in <c>requests.json</c>: its entry exactly as
    /// <see cref="Save(IReadOnlyList{StoredRequest})"/> writes it, without the comma between entries or the wrapper
    /// around the list (docs/desktop.md, the asker's share).</summary>
    public static long EntryBytes(StoredRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            WriteEntry(writer, request);
        }

        return buffer.Length;
    }

    private static void WriteEntry(Utf8JsonWriter writer, StoredRequest request)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("record");
        RequestRecords.Write(writer, request.Record);
        StrictJson.WriteTime(writer, "at", request.At);
        writer.WriteNumber("revision", request.Revision);
        writer.WriteStartArray("commentIds");
        foreach (CommentKey key in request.CommentIds)
        {
            writer.WriteStartObject();
            writer.WriteString("author", key.Author.Value);
            writer.WriteString("commentId", key.CommentId);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        StrictJson.WriteStrings(writer, "answered", request.Answered.Select(id => id.Value));
        StrictJson.WriteStringOrNull(writer, "ownVerdict", request.OwnVerdict);
        writer.WriteStartArray("deliveries");
        foreach (Delivery delivery in request.Deliveries)
        {
            writer.WriteStartObject();
            writer.WriteString("participant", delivery.Participant.Value);
            writer.WriteString("outboxId", delivery.OutboxId);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        StrictJson.WriteTime(writer, "reminded", request.Reminded);
        StrictJson.WriteTime(writer, "reopened", request.Reopened);
        writer.WriteStartArray("droppedComments");
        foreach (DroppedComment dropped in request.DroppedComments)
        {
            writer.WriteStartObject();
            writer.WriteString("commentId", dropped.CommentId);
            StrictJson.WriteTime(writer, "at", dropped.At);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    /// <summary>Copies the file as it is to <see cref="CopyFileName"/> of <paramref name="version"/>, unless that copy
    /// exists already (it is never overwritten) or the file is gone. Throws <see cref="RequestCopyException"/> when
    /// the copy cannot be looked for or written; a failure to read <c>requests.json</c> itself keeps its own
    /// exception, so the copy is not named as the cause.</summary>
    private void KeepCopy(IdentityLock held, int version)
    {
        string name = CopyFileName(version);
        bool kept;
        try
        {
            kept = OwnerOnlyFile.Exists(Path.Combine(folder, name));
        }
        catch (Exception error) when (IsCopyError(error))
        {
            throw new RequestCopyException();
        }

        if (kept)
        {
            return;
        }

        byte[]? current = file.ReadOrNull();
        if (current is null)
        {
            return;
        }

        try
        {
            BeforeWrite?.Invoke(name);
            held.Write(name, current, overwrite: false);
        }
        catch (Exception error) when (IsCopyError(error))
        {
            throw new RequestCopyException();
        }
    }

    private static bool IsCopyError(Exception error)
    {
        return error is IdentityException or IOException or UnauthorizedAccessException;
    }

    private static StoredRequest Read(JsonElement element, string error, int version)
    {
        bool version1 = version == 1;
        string[] names = version switch
        {
            1 => Version1Names,
            < 5 => Version4Names,
            < Version => Version6Names,
            _ => Names,
        };
        StrictJson json = StrictJson.Object(element, error, names);
        List<CommentKey> commentIds = [];
        foreach (JsonElement item in json.Array("commentIds"))
        {
            StrictJson key = StrictJson.Object(item, error, "author", "commentId");
            commentIds.Add(new CommentKey(key.ParticipantOf("author"), key.Id("commentId")));
        }

        List<Delivery> deliveries = [];
        foreach (JsonElement item in json.Array("deliveries"))
        {
            StrictJson delivery = StrictJson.Object(item, error, "participant", "outboxId");
            string outboxId = delivery.String("outboxId");
            if (string.IsNullOrEmpty(outboxId))
            {
                throw new IdentityException(error);
            }

            deliveries.Add(new Delivery(delivery.ParticipantOf("participant"), outboxId));
        }

        List<DroppedComment> dropped = [];
        if (version >= Version)
        {
            foreach (JsonElement item in json.Array("droppedComments"))
            {
                StrictJson entry = StrictJson.Object(item, error, "commentId", "at");
                dropped.Add(new DroppedComment(entry.Id("commentId"), entry.Time("at")));
            }
        }

        long revision = json.Long("revision");
        if (revision < 0)
        {
            throw new IdentityException(error);
        }

        return new StoredRequest
        {
            Record = version switch
            {
                1 => RequestRecords.ReadVersion1(json.Value("record")),
                2 => RequestRecords.ReadVersion2(json.Value("record")),
                3 => RequestRecords.ReadVersion3(json.Value("record")),
                < 6 => RequestRecords.ReadVersion5(json.Value("record")),
                _ => RequestRecords.Read(json.Value("record")),
            },
            At = json.Time("at"),
            Revision = revision,
            CommentIds = commentIds,
            Answered = json.Participants("answered"),
            OwnVerdict = json.StringOrNull("ownVerdict"),
            Deliveries = deliveries,
            Reminded = version1 ? null : json.TimeOrNull("reminded"),
            Reopened = version < 5 ? null : json.TimeOrNull("reopened"),
            DroppedComments = dropped,
        };
    }
}
