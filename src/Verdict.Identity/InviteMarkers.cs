using System.Security.Cryptography;
using System.Text.Json;
using Verdict.Core.Identity;
using Verdict.Core.Messages;
using Verdict.Native;

namespace Verdict.Identity;

/// <summary>The open invites of every program on one data folder, in <c>invites.json</c>
/// (<c>{"version":1,"invites":[{"id":"…","expiresAt":"…"}]}</c>): for each only a random id and when it expires,
/// never the code or anything made from it. A program that cannot match an invite reply sees from it that another
/// one may (docs/identity.md, "Two apps, one folder"). Written under the identity lock. Not thread-safe.</summary>
public sealed class InviteMarkers
{
    public const string FileName = "invites.json";

    /// <summary>How long an invite is open at most; an entry that claims to be open longer is ignored.</summary>
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromMinutes(60);

    private const int IdHexDigits = 32;

    private const long MaxFileBytes = 64 * 1024;

    private readonly JsonFile file;

    public InviteMarkers(string folder)
        : this(folder, NativeFile.EffectiveUser(), NativePlatform.Current)
    {
    }

    internal InviteMarkers(string folder, uint? owner, NativePlatform platform)
    {
        file = new JsonFile(folder, FileName, "The invite file", MaxFileBytes, owner, platform);
    }

    /// <summary>Lists an invite that is open until <paramref name="expiresAt"/> and returns its id; drops those
    /// not open at <paramref name="now"/>.</summary>
    public string Add(PeerStore.PeerLock held, DateTimeOffset expiresAt, DateTimeOffset now)
    {
        string id = RandomNumberGenerator.GetHexString(IdHexDigits, lowercase: true);
        List<Marker> open = Read().Where(marker => IsOpen(marker, now)).ToList();
        open.Add(new Marker(id, expiresAt));
        Save(held, open);
        return id;
    }

    /// <summary>Takes the invites <paramref name="ids"/> off the list; writes nothing when none is there.</summary>
    public void Remove(PeerStore.PeerLock held, IReadOnlyCollection<string> ids)
    {
        List<Marker> listed = Read();
        List<Marker> left = listed.Where(marker => !ids.Contains(marker.Id)).ToList();
        if (left.Count != listed.Count)
        {
            Save(held, left);
        }
    }

    /// <summary>True when an invite that is not one of <paramref name="own"/> is open at <paramref name="now"/>.
    /// </summary>
    public bool AnyOther(IReadOnlyCollection<string> own, DateTimeOffset now)
    {
        return Read().Any(marker => IsOpen(marker, now) && !own.Contains(marker.Id));
    }

    private static bool IsOpen(Marker marker, DateTimeOffset now)
    {
        return marker.ExpiresAt > now && marker.ExpiresAt <= now + MaxLifetime;
    }

    private void Save(PeerStore.PeerLock held, List<Marker> markers)
    {
        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteStartArray("invites");
            foreach (Marker marker in markers)
            {
                writer.WriteStartObject();
                writer.WriteString("id", marker.Id);
                StrictJson.WriteTime(writer, "expiresAt", marker.ExpiresAt);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        file.Write(file.LockOf(held), buffer.ToArray());
    }

    private List<Marker> Read()
    {
        byte[]? bytes = file.ReadOrNull();
        if (bytes is null)
        {
            return [];
        }

        string error = file.Invalid;
        return StrictJson.Parse(bytes, error, root =>
        {
            StrictJson json = StrictJson.Object(root, error, "version", "invites");
            if (json.Long("version") != 1)
            {
                throw new IdentityException(error);
            }

            List<Marker> markers = [];
            foreach (JsonElement element in json.Array("invites"))
            {
                StrictJson marker = StrictJson.Object(element, error, "id", "expiresAt");
                string id = marker.String("id");
                if (id.Length != IdHexDigits || !id.All(char.IsAsciiHexDigitLower))
                {
                    throw new IdentityException(error);
                }

                markers.Add(new Marker(id, marker.Time("expiresAt")));
            }

            return markers;
        });
    }

    private sealed record Marker(string Id, DateTimeOffset ExpiresAt);
}
