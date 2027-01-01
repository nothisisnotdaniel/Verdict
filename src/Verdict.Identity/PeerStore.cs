using System.Buffers.Text;
using System.Text.Json;
using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Native;

namespace Verdict.Identity;

/// <summary>Keeps the peer book in <c>peers.json</c> in the data folder (docs/identity.md):
/// <c>{"version":2,"peers":[{"card":"&lt;peer card&gt;","verified":"&lt;fingerprint&gt;"|null}, …]}</c>, written
/// owner-only (0600 on Unix) and replaced atomically. A version 1 file (<c>"peers":["&lt;card&gt;", …]</c>) loads
/// with every peer Unverified; the next save keeps it as <c>peers.v1.json</c> first. Once a peer was removed the root
/// also has <c>"removed":[{"id":"&lt;participant id&gt;","name":"…"}, …]</c> (<see cref="PeerBook.Removed"/>).
/// Every write holds
/// <see cref="IdentityLock"/> and goes through a temp file with a random name; loading takes no lock. Another
/// program (Context) may write the same file: <see cref="Change"/> applies a change to the book on disk, and
/// <see cref="LoadIfChanged"/> tells when the file differs from what this store last loaded or saved. A file that
/// is gone although this store has seen one is refused by both, as an unreadable file is: every write moves a
/// complete file into place, so no writer makes it vanish. One store is not thread-safe; its user serialises the
/// calls, all but <see cref="LockForChange"/>, which only waits for the lock and may run beside them.</summary>
public sealed class PeerStore
{
    public const string FileName = "peers.json";

    /// <summary>The copy of a version 1 <c>peers.json</c> the first version 2 save keeps.</summary>
    public const string Version1FileName = "peers.v1.json";

    private const string Invalid = "The peer file is not valid.";

    private const string Gone = "The peer file is gone.";

    /// <summary>Far above any real peer list (a card is at most 249 characters).</summary>
    private const long MaxFileBytes = 1024 * 1024;

    private readonly string folder;
    private readonly uint? owner;
    private readonly NativePlatform platform;
    private readonly TimeSpan lockWait;
    private int lockBusyCount;

    /// <summary>The bytes of peers.json this store last loaded or saved; null when there was no file. Not null
    /// means this store has seen a file, whatever its number of peers.</summary>
    private byte[]? seen;

    /// <summary>Size and write time of the file last loaded or saved.</summary>
    private FileStamp seenStamp;

    public PeerStore(string folder)
        : this(folder, NativeFile.EffectiveUser(), NativePlatform.Current)
    {
    }

    /// <param name="owner">The uid that must own the folder and peers.json (the process's effective uid; tests pass
    /// another one); null on Windows.</param>
    /// <param name="platform">The Unix flavour (<see cref="NativePlatform.Current"/>; tests pass an unknown
    /// one).</param>
    internal PeerStore(string folder, uint? owner, NativePlatform platform)
        : this(folder, owner, platform, IdentityLock.DefaultWait)
    {
    }

    /// <param name="lockWait">How long a write waits for <see cref="IdentityLock"/> (tests pass zero: one
    /// try).</param>
    internal PeerStore(string folder, uint? owner, NativePlatform platform, TimeSpan lockWait)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        this.folder = folder;
        this.owner = owner;
        this.platform = platform;
        this.lockWait = lockWait;
    }

    /// <summary>Called with the file name before <c>peers.json</c> is written (tests let it throw to stand for a
    /// disk that refuses the write).</summary>
    internal Action<string>? BeforeWrite { get; set; }

    /// <summary>How many tries for the lock found it held by another holder.</summary>
    internal int LockBusyCount => Volatile.Read(ref lockBusyCount);

    /// <summary>The book of <paramref name="own"/> with the stored peers; empty when there is no file yet. Throws
    /// <see cref="IdentityException"/> when the file is not valid, or is not a regular owner-only file (a link, a
    /// folder, a FIFO or device, another owner, or a mode that grants group or others any access), or when the data
    /// folder is a link or owned by another user (<see cref="OwnerOnlyFile"/>): the peer book is the trust
    /// anchor. A load that finds no file makes this a store that has seen none: <see cref="LoadIfChanged"/> and
    /// <see cref="Change"/> no longer refuse the missing file then.</summary>
    public PeerBook Load(PublicIdentity own)
    {
        ArgumentNullException.ThrowIfNull(own);
        FileStamp stamp = FileStamp.Of(Path.Combine(folder, FileName));
        byte[]? bytes = ReadOrNull();
        PeerBook book = Parse(own, bytes);
        seen = bytes;
        seenStamp = stamp;
        return book;
    }

    /// <summary>Null when the bytes of <c>peers.json</c> equal those this store last loaded or saved (also when
    /// there was and is no file); otherwise the book of the file as it is now, as <see cref="Load"/> returns it.
    /// Throws as <see cref="Load"/> does for a file that is not valid or not safe, and
    /// <see cref="IdentityException"/> "The peer file is gone." when this store has seen a file and there is none
    /// now (never an empty book: the caller must not go on as if every peer were removed); the next call reads
    /// again then.</summary>
    public PeerBook? LoadIfChanged(PublicIdentity own)
    {
        ArgumentNullException.ThrowIfNull(own);
        FileStamp stamp = FileStamp.Of(Path.Combine(folder, FileName));
        byte[]? bytes = ReadOrNull();
        if (bytes is null)
        {
            return seen is null ? null : throw new IdentityException(Gone);
        }

        if (seen is not null && bytes.AsSpan().SequenceEqual(seen))
        {
            seenStamp = stamp;
            return null;
        }

        PeerBook book = Parse(own, bytes);
        seen = bytes;
        seenStamp = stamp;
        return book;
    }

    /// <summary>The cheap check for a change by another program: size and write time.</summary>
    public bool LooksChanged => FileStamp.Of(Path.Combine(folder, FileName)) != seenStamp;

    /// <summary>Writes every peer of <paramref name="book"/> (creating the folder 0700 if missing), holding the
    /// lock. It replaces whatever another program wrote since the load: use <see cref="Change"/> to keep that.
    /// Throws <see cref="IdentityException"/> "The data folder is in use by another program." (nothing written)
    /// when the lock stays held past the wait limit.</summary>
    public void Save(PeerBook book)
    {
        ArgumentNullException.ThrowIfNull(book);
        OwnerOnlyFile.PrepareFolder(folder, owner, platform);
        using IdentityLock held = AcquireLock(lockWait);
        Write(held, book);
    }

    /// <summary>Reads <c>peers.json</c> from disk, applies <paramref name="change"/> to that book, saves it and
    /// returns it, all under the lock, so a peer another program added in between is kept. When
    /// <paramref name="change"/> throws, nothing is written and its exception passes through. Throws as
    /// <see cref="Load"/> and <see cref="Save"/> do. When this store has seen a file and there is none now, it
    /// throws <see cref="IdentityException"/> "The peer file is gone." without calling <paramref name="change"/>
    /// and writes no file (a new one would hold only the changed peer); a store that has seen none creates
    /// it.</summary>
    public PeerBook Change(PublicIdentity own, Action<PeerBook> change)
    {
        ArgumentNullException.ThrowIfNull(own);
        ArgumentNullException.ThrowIfNull(change);
        using PeerLock held = LockForChange(lockWait);
        return Change(held, own, change);
    }

    /// <summary>How long <see cref="Change(PublicIdentity, Action{PeerBook})"/> and <see cref="Save"/> wait for the
    /// identity lock (<see cref="IdentityLock.DefaultWait"/> unless a test passed another wait).</summary>
    public TimeSpan LockWait => lockWait;

    /// <summary>Takes the identity lock for a change (creating the data folder 0700 if missing), trying again until
    /// <paramref name="wait"/> has passed; zero means one try. It touches nothing of what this store has loaded or
    /// saved, so its caller may wait for it on another thread while it serialises the store's other calls; it then
    /// passes the lock to <see cref="Change(PeerLock, PublicIdentity, Action{PeerBook})"/> and disposes it. Throws
    /// <see cref="IdentityException"/> "The data folder is in use by another program." when the lock stays held
    /// past the wait, and as <see cref="Save"/> does for a refused folder.</summary>
    public PeerLock LockForChange(TimeSpan wait)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(wait, TimeSpan.Zero);
        OwnerOnlyFile.PrepareFolder(folder, owner, platform);
        return new PeerLock(this, AcquireLock(wait));
    }

    /// <summary>As <see cref="Change(PublicIdentity, Action{PeerBook})"/>, with the identity lock
    /// <paramref name="held"/> already taken by <see cref="LockForChange"/> of this store (and not yet
    /// disposed).</summary>
    public PeerBook Change(PeerLock held, PublicIdentity own, Action<PeerBook> change)
    {
        ArgumentNullException.ThrowIfNull(held);
        ArgumentNullException.ThrowIfNull(own);
        ArgumentNullException.ThrowIfNull(change);
        IdentityLock taken = held.For(this);
        byte[]? bytes = ReadOrNull();
        if (bytes is null && seen is not null)
        {
            throw new IdentityException(Gone);
        }

        PeerBook book = Parse(own, bytes);
        change(book);
        Write(taken, book);
        return book;
    }

    private IdentityLock AcquireLock(TimeSpan wait)
    {
        return IdentityLock.Acquire(
            folder, owner, platform, wait, () => Interlocked.Increment(ref lockBusyCount));
    }

    /// <summary>The bytes of peers.json, or null when there is no file; the folder and the file are checked as
    /// <see cref="Load"/> says.</summary>
    private byte[]? ReadOrNull()
    {
        if (OwnerOnlyFile.Exists(folder))
        {
            // As KeyStore does: a data folder that others can write lets them swap peers.json.
            OwnerOnlyFile.PrepareFolder(folder, owner, platform);
        }

        string path = Path.Combine(folder, FileName);
        return OwnerOnlyFile.Exists(path) ? ReadFile(path) : null;
    }

    private static PeerBook Parse(PublicIdentity own, byte[]? bytes)
    {
        PeerBook book = new(own);
        if (bytes is null)
        {
            return book;
        }

        List<(PublicIdentity Peer, string? Verified)> entries = [];
        List<RemovedPeer> removed = [];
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

            if (number == 2)
            {
                removed = ParseRemoved(root);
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
                && string.Equals(verified, Fingerprint.Of(peer), StringComparison.Ordinal))
            {
                book.SetVerified(peer.SigningKey, true);
            }
        }

        foreach (RemovedPeer entry in removed)
        {
            try
            {
                book.RestoreRemoved(entry);
            }
            catch (IdentityException)
            {
                throw new IdentityException(Invalid);
            }
        }

        return book;
    }

    private void Write(IdentityLock held, PeerBook book)
    {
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
                    writer.WriteString("verified", Fingerprint.Of(peer));
                }
                else
                {
                    writer.WriteNull("verified");
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            if (book.Removed.Count > 0)
            {
                writer.WriteStartArray("removed");
                foreach (RemovedPeer entry in book.Removed)
                {
                    writer.WriteStartObject();
                    writer.WriteString("id", ParticipantId.FromSigningKey(entry.SigningKey).Value);
                    writer.WriteString("name", entry.Name);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        byte[] bytes = buffer.ToArray();
        if (bytes.LongLength > MaxFileBytes)
        {
            // A read would refuse such a file, so the old one stays.
            throw new IdentityException(Invalid);
        }

        KeepVersion1(held, Path.Combine(folder, FileName));
        BeforeWrite?.Invoke(FileName);
        held.Write(FileName, bytes, overwrite: true);
        seen = bytes;
        seenStamp = FileStamp.Of(Path.Combine(folder, FileName));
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

    /// <summary>The optional root property <c>removed</c> (at most once): an array of entries with exactly
    /// <c>id</c> (a participant id) and <c>name</c> (1 to 100 UTF-8 bytes, not blank), each a string and
    /// once.</summary>
    private static List<RemovedPeer> ParseRemoved(JsonElement root)
    {
        List<RemovedPeer> removed = [];
        bool found = false;
        foreach (JsonProperty property in root.EnumerateObject())
        {
            if (!property.NameEquals("removed"))
            {
                continue;
            }

            if (found || property.Value.ValueKind != JsonValueKind.Array)
            {
                throw new IdentityException(Invalid);
            }

            found = true;
            foreach (JsonElement entry in property.Value.EnumerateArray())
            {
                removed.Add(ParseRemovedEntry(entry));
            }
        }

        return removed;
    }

    private static RemovedPeer ParseRemovedEntry(JsonElement entry)
    {
        if (entry.ValueKind != JsonValueKind.Object)
        {
            throw new IdentityException(Invalid);
        }

        string? id = null;
        string? name = null;
        foreach (JsonProperty property in entry.EnumerateObject())
        {
            if (property.NameEquals("id") && id is null)
            {
                id = TextOf(property.Value);
            }
            else if (property.NameEquals("name") && name is null)
            {
                name = TextOf(property.Value);
            }
            else
            {
                throw new IdentityException(Invalid);
            }
        }

        if (id is null || name is null)
        {
            throw new IdentityException(Invalid);
        }

        try
        {
            byte[] key = Base64Url.DecodeFromChars(id);
            // Only the canonical text of the id: no padding, no white space, no spare bits.
            if (!string.Equals(Base64Url.EncodeToString(key), id, StringComparison.Ordinal))
            {
                throw new IdentityException(Invalid);
            }

            return new RemovedPeer(key, name);
        }
        catch (Exception error) when (error is FormatException or IdentityException)
        {
            throw new IdentityException(Invalid);
        }
    }

    private static string TextOf(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            throw new IdentityException(Invalid);
        }

        try
        {
            return value.GetString()!;
        }
        catch (InvalidOperationException)
        {
            // An escaped lone surrogate is no text.
            throw new IdentityException(Invalid);
        }
    }

    private byte[] ReadFile(string path)
    {
        return OwnerOnlyFile.Read(path, "The peer file", 1, MaxFileBytes, Invalid, owner, platform);
    }

    /// <summary>Before a version 2 save over a version 1 <c>peers.json</c>: copies it owner-only to
    /// <c>peers.v1.json</c>, never over an existing copy.</summary>
    private void KeepVersion1(IdentityLock held, string path)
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

        held.Write(Version1FileName, bytes, overwrite: false);
    }

    /// <summary>The identity lock taken for one change of <c>peers.json</c> or another file of the folder
    /// (<see cref="LockForChange"/>); disposing it releases the lock.</summary>
    public sealed class PeerLock : IDisposable
    {
        private readonly PeerStore store;
        private readonly IdentityLock held;
        private bool disposed;

        internal PeerLock(PeerStore store, IdentityLock held)
        {
            this.store = store;
            this.held = held;
        }

        public void Dispose()
        {
            if (!disposed)
            {
                disposed = true;
                held.Dispose();
            }
        }

        /// <summary>The lock, when it is still held and was taken by <paramref name="user"/>.</summary>
        internal IdentityLock For(PeerStore user)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!ReferenceEquals(store, user))
            {
                throw new ArgumentException("The lock is of another peer store.", nameof(user));
            }

            return held;
        }

        /// <summary>The lock, when it is still held and is the one of <paramref name="folder"/>: for the other stores
        /// of the same data folder.</summary>
        internal IdentityLock In(string folder)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (Path.GetFullPath(store.folder) != Path.GetFullPath(folder))
            {
                throw new ArgumentException("The lock is of another data folder.", nameof(folder));
            }

            return held;
        }
    }
}
