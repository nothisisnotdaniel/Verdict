using System.Text.Json;
using Verdict.Core.Identity;
using Verdict.Core.Messages;

namespace Verdict.Identity;

/// <summary>Keeps every <see cref="StoredRequest"/> in <c>requests.json</c> in the data folder (docs/desktop.md):
/// <c>{"version":3,"requests":[{"record":{…},"at","revision","commentIds","answered","ownVerdict","deliveries",
/// "reminded"}]}</c>, the record as <see cref="RequestRecords"/> writes it; read and written like <c>peers.json</c>
/// (<see cref="JsonFile"/>). A version 1 file (no <c>reminded</c>, records without <c>escalatedAt</c> and
/// <c>decidedByAsker</c>) still loads: no reminder, not escalated, not decided by the asker. A version 1 or 2 file
/// (records without <c>round</c>, <c>pastRounds</c> and <c>supersedes</c>) loads as round 1, no past rounds,
/// superseding nothing. Load checks the shape only; the desktop checks each record with
/// <c>DecisionRequest.FromRecord</c>.</summary>
public sealed class RequestStore
{
    public const string FileName = "requests.json";

    private const long MaxFileBytes = 64L * 1024 * 1024;

    public const int Version = 3;

    private static readonly string[] Names =
    [
        "record", "at", "revision", "commentIds", "answered", "ownVerdict", "deliveries", "reminded",
    ];

    private static readonly string[] Version1Names = Names[..^1];

    private readonly JsonFile file;

    public RequestStore(string folder)
        : this(folder, NativeFile.EffectiveUser(), NativePlatform.Current)
    {
    }

    /// <param name="owner">The uid that must own the folder and file (tests pass another one); null on
    /// Windows.</param>
    internal RequestStore(string folder, uint? owner, NativePlatform platform)
    {
        file = new JsonFile(folder, FileName, "The request file", MaxFileBytes, owner, platform);
    }

    /// <summary>Every stored request in the saved order; none when there is no file. Throws
    /// <see cref="IdentityException"/> for a file that is not valid or not a regular owner-only file.</summary>
    public IReadOnlyList<StoredRequest> Load()
    {
        byte[]? bytes = file.ReadOrNull();
        if (bytes is null)
        {
            return [];
        }

        string error = file.Invalid;
        try
        {
            return StrictJson.Parse(bytes, error, root =>
            {
                StrictJson json = StrictJson.Object(root, error, "version", "requests");
                long version = json.Long("version");
                if (version < 1 || version > Version)
                {
                    throw new IdentityException(error);
                }

                List<StoredRequest> requests = [];
                foreach (JsonElement element in json.Array("requests"))
                {
                    requests.Add(Read(element, error, version));
                }

                return requests;
            });
        }
        catch (IdentityException)
        {
            throw new IdentityException(error);
        }
    }

    public void Save(IReadOnlyList<StoredRequest> requests)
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
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        file.Write(buffer.ToArray());
    }

    private static StoredRequest Read(JsonElement element, string error, long version)
    {
        bool version1 = version == 1;
        StrictJson json = StrictJson.Object(element, error, version1 ? Version1Names : Names);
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
                _ => RequestRecords.Read(json.Value("record")),
            },
            At = json.Time("at"),
            Revision = revision,
            CommentIds = commentIds,
            Answered = json.Participants("answered"),
            OwnVerdict = json.StringOrNull("ownVerdict"),
            Deliveries = deliveries,
            Reminded = version1 ? null : json.TimeOrNull("reminded"),
        };
    }
}
