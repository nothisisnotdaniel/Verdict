using System.Text.Json;
using Verdict.Core.Identity;

namespace Verdict.Identity;

/// <summary>Keeps the peer book in <c>peers.json</c> in the data folder (docs/identity.md):
/// <c>{"version":1,"peers":["&lt;peer card&gt;", …]}</c>, written owner-only (0600 on Unix) and replaced
/// atomically.</summary>
public sealed class PeerStore
{
    public const string FileName = "peers.json";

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

        byte[] bytes = OwnerOnlyFile.Read(
            path, "The peer file", 1, MaxFileBytes, "The peer file is not valid.", owner, platform);
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 3 });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("version", out JsonElement version)
                || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out int number)
                || number != 1
                || !root.TryGetProperty("peers", out JsonElement peers)
                || peers.ValueKind != JsonValueKind.Array)
            {
                throw new IdentityException("The peer file is not valid.");
            }

            foreach (JsonElement card in peers.EnumerateArray())
            {
                if (card.ValueKind != JsonValueKind.String)
                {
                    throw new IdentityException("The peer file is not valid.");
                }

                book.Add(PeerCard.Parse(card.GetString()!));
            }
        }
        catch (JsonException)
        {
            throw new IdentityException("The peer file is not valid.");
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
            writer.WriteNumber("version", 1);
            writer.WriteStartArray("peers");
            foreach (PublicIdentity peer in book.Peers)
            {
                writer.WriteStringValue(PeerCard.Format(peer));
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        string path = Path.Combine(folder, FileName);
        string temporary = path + ".new";
        File.Delete(temporary);
        KeyStore.CreateOwnerOnly(temporary, buffer.ToArray());
        File.Move(temporary, path, overwrite: true);
    }
}
