using System.Text.Json;
using Verdict.Core.Identity;

namespace Verdict.Identity;

/// <summary>Keeps the peer book in <c>peers.json</c> in the data folder (docs/identity.md):
/// <c>{"version":2,"peers":[{"card":"&lt;peer card&gt;","verified":"&lt;fingerprint&gt;"|null}, …]}</c>, written
/// owner-only (0600 on Unix) and replaced atomically. A version 1 file (<c>"peers":["&lt;card&gt;", …]</c>) loads
/// with every peer Unverified; the next save keeps it as <c>peers.v1.json</c> first.</summary>
public sealed class PeerStore
{
    public const string FileName = "peers.json";

    /// <summary>The copy of a version 1 <c>peers.json</c> the first version 2 save keeps.</summary>
    public const string Version1FileName = "peers.v1.json";

    private const string Invalid = "The peer file is not valid.";

    /// <summary>Far above any real peer list (a card is at most 249 characters).</summary>
    private const long MaxFileBytes = 1024 * 1024;

    private readonly string folder;
    private readonly uint? owner;
    private readonly NativePlatform platform;

    public PeerStore(string folder)
        : this(folder, NativeFile.EffectiveUser(), NativePlatform.Current)
    {
    }

    /// <param name="owner">The uid that must own the folder and peers.json (the process's effective uid; tests pass
    /// another one); null on Windows.</param>
    /// <param name="platform">The Unix flavour (<see cref="NativePlatform.Current"/>; tests pass an unknown
    /// one).</param>
    internal PeerStore(string folder, uint? owner, NativePlatform platform)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        this.folder = folder;
        this.owner = owner;
        this.platform = platform;
    }

    /// <summary>The book of <paramref name="own"/> with the stored peers; empty when there is no file yet. Throws
    /// <see cref="IdentityException"/> when the file is not valid, or is not a regular owner-only file (a link, a
    /// folder, a FIFO or device, another owner, or a mode that grants group or others any access), or when the data
    /// folder is a link or owned by another user (<see cref="OwnerOnlyFile"/>): the peer book is the trust
    /// anchor.</summary>
    public PeerBook Load(PublicIdentity own)
    {
        ArgumentNullException.ThrowIfNull(own);
        PeerBook book = new(own);
        if (OwnerOnlyFile.Exists(folder))
        {
            // As KeyStore does: a data folder that others can write lets them swap peers.json.
            OwnerOnlyFile.PrepareFolder(folder, owner, platform);
        }

        string path = Path.Combine(folder, FileName);
        if (!OwnerOnlyFile.Exists(path))
        {
            return book;
        }

        byte[] bytes = ReadFile(path);
        List<(PublicIdentity Peer, string? Verified)> entries = [];
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 4 });
            JsonElement root = document.RootElement;
            int number = VersionOf(root);
            if ((number != 1 && number != 2)
                || !root.TryGetProperty("peers", out JsonElement peers)
                || peers.ValueKind != JsonValueKind.Array)
            {
                throw new IdentityException(Invalid);
            }

            foreach (JsonElement entry in peers.EnumerateArray())
            {
                entries.Add(number == 1 ? (ParseCard(entry), null) : ParseEntry(entry));
            }
        }
        catch (JsonException)
        {
            throw new IdentityException(Invalid);
        }

        // Flags after every add: a later peer of the same name would clear an earlier one's flag.
        foreach ((PublicIdentity peer, _) in entries)
        {
            book.Add(peer);
        }

        foreach ((PublicIdentity peer, string? verified) in entries)
        {
            if (verified is not null
                && string.Equals(verified, Fingerprint.Of(peer.SigningKey), StringComparison.Ordinal))
            {
                book.SetVerified(peer.SigningKey, true);
            }
        }

        return book;
    }

    /// <summary>Writes every peer of <paramref name="book"/> (creating the folder 0700 if missing).</summary>
    public void Save(PeerBook book)
    {
        ArgumentNullException.ThrowIfNull(book);
        OwnerOnlyFile.PrepareFolder(folder, owner, platform);
        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 2);
            writer.WriteStartArray("peers");
            foreach (PublicIdentity peer in book.Peers)
            {
                writer.WriteStartObject();
                writer.WriteString("card", PeerCard.Format(peer));
                if (book.IsVerified(peer.SigningKey))
                {
                    writer.WriteString("verified", Fingerprint.Of(peer.SigningKey));
                }
                else
                {
                    writer.WriteNull("verified");
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        string path = Path.Combine(folder, FileName);
        KeepVersion1(path);
        string temporary = path + ".new";
        File.Delete(temporary);
        KeyStore.CreateOwnerOnly(temporary, buffer.ToArray());
        File.Move(temporary, path, overwrite: true);
    }

    private static int VersionOf(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("version", out JsonElement version)
            || version.ValueKind != JsonValueKind.Number
            || !version.TryGetInt32(out int number))
        {
            throw new IdentityException(Invalid);
        }

        return number;
    }

    private static PublicIdentity ParseCard(JsonElement card)
    {
        if (card.ValueKind != JsonValueKind.String)
        {
            throw new IdentityException(Invalid);
        }

        return PeerCard.Parse(card.GetString()!);
    }

    /// <summary>One version 2 entry: exactly <c>card</c> (a string) and <c>verified</c> (a string or null), each
    /// once.</summary>
    private static (PublicIdentity Peer, string? Verified) ParseEntry(JsonElement entry)
    {
        if (entry.ValueKind != JsonValueKind.Object)
        {
            throw new IdentityException(Invalid);
        }

        JsonElement? card = null;
        JsonElement? verified = null;
        foreach (JsonProperty property in entry.EnumerateObject())
        {
            if (property.NameEquals("card") && card is null)
            {
                card = property.Value;
            }
            else if (property.NameEquals("verified") && verified is null)
            {
                verified = property.Value;
            }
            else
            {
                throw new IdentityException(Invalid);
            }
        }

        if (card is null
            || verified is not { } flag
            || (flag.ValueKind != JsonValueKind.String && flag.ValueKind != JsonValueKind.Null))
        {
            throw new IdentityException(Invalid);
        }

        return (ParseCard(card.Value), flag.ValueKind == JsonValueKind.String ? flag.GetString() : null);
    }

    private byte[] ReadFile(string path)
    {
        return OwnerOnlyFile.Read(path, "The peer file", 1, MaxFileBytes, Invalid, owner, platform);
    }

    /// <summary>Before a version 2 save over a version 1 <c>peers.json</c>: copies it owner-only to
    /// <c>peers.v1.json</c>, never over an existing copy.</summary>
    private void KeepVersion1(string path)
    {
        string copy = Path.Combine(folder, Version1FileName);
        if (!OwnerOnlyFile.Exists(path) || OwnerOnlyFile.Exists(copy))
        {
            return;
        }

        byte[] bytes = ReadFile(path);
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 4 });
            if (VersionOf(document.RootElement) != 1)
            {
                return;
            }
        }
        catch (Exception error) when (error is JsonException or IdentityException)
        {
            // Not a version 1 file: nothing to keep (Load refused it, or it was never there).
            return;
        }

        KeyStore.CreateOwnerOnly(copy, bytes);
    }
}
