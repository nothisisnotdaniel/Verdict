using System.Buffers.Text;
using System.Text.Json;
using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Native;

namespace Verdict.Identity;

/// <summary>Keeps the peer book in <c>peers.json</c> in the data folder (docs/identity.md):
/// <c>{"version":3,"peers":[{"card":"&lt;peer card&gt;","verified":"&lt;fingerprint&gt;"|null}, …]}</c>, written
/// owner-only (0600 on Unix) and replaced atomically. Once a peer was removed the root also has
/// <c>"removed":[{"id":"&lt;participant id&gt;","name":"…"}, …]</c> (<see cref="PeerBook.Removed"/>). A version 2 file
/// has the same shape; a version 1 file (<c>"peers":["&lt;card&gt;", …]</c>) has every peer Unverified. Only a store
/// made to convert older files reads and writes a folder with one of those: its first write keeps the old file as
/// <c>peers.v1.json</c> or <c>peers.v2.json</c> first. Any other store refuses every folder that
/// <see cref="FolderCheck"/> does not call new or ready, before it creates or changes anything.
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

    /// <summary>The number this version writes. Every build that only knows 1 and 2 refuses it.</summary>
    public const int Version = 3;

    /// <summary>The copy of a version 1 <c>peers.json</c> that the first write over it keeps.</summary>
    public const string Version1FileName = "peers.v1.json";

    /// <summary>The copy of a version 2 <c>peers.json</c> that the first write over it keeps.</summary>
    public const string Version2FileName = "peers.v2.json";

    /// <summary>The message for a folder an older Verdict wrote (<see cref="FolderState.NeedsUpdate"/>).</summary>
    public const string NeedsUpdate = "Verdict needs an update.";

    /// <summary>The message for a folder that lost its contacts file
    /// (<see cref="FolderState.ContactsMissing"/>).</summary>
    public const string ContactsMissing = "The contacts file is missing.";

    /// <summary>The message for a damaged <c>peers.json</c> and for one of an unknown or newer version.</summary>
    public const string Invalid = "The peer file is not valid.";

    /// <summary>The message when the file this store has seen is no longer there.</summary>
    public const string Gone = "The peer file is gone.";

    /// <summary>The message for a folder with contacts, or signs of them, and a key file missing.</summary>
    internal const string KeyMissing = "A key file is missing.";

    /// <summary>Far above any real peer list (a card is at most 249 characters).</summary>
    private const long MaxFileBytes = 1024 * 1024;

    private readonly string folder;
    private readonly uint? owner;
    private readonly NativePlatform platform;
    private readonly TimeSpan lockWait;
    private readonly bool convertOlder;
    private int lockBusyCount;

    /// <summary>The bytes of peers.json this store last loaded or saved; null when there was no file. Not null
    /// means this store has seen a file, whatever its number of peers. Volatile: <see cref="LockForChange"/> may ask
    /// for it beside another call.</summary>
    private volatile byte[]? seen;

    /// <summary>Size and write time of the file last loaded or saved.</summary>
    private FileStamp seenStamp;

    /// <summary>A store that does not convert: it refuses a folder that an older Verdict wrote.</summary>
    public PeerStore(string folder)
        : this(folder, convertOlder: false)
    {
    }

    /// <param name="convertOlder">True only in Verdict itself: a file of version 1 or 2 is read, and written as
    /// version 3 after a copy was kept. False: such a folder is refused and left as it is.</param>
    public PeerStore(string folder, bool convertOlder)
        : this(folder, NativeFile.EffectiveUser(), NativePlatform.Current, convertOlder)
    {
    }

    /// <param name="owner">The uid that must own the folder and peers.json (the process's effective uid; tests pass
    /// another one); null on Windows.</param>
    /// <param name="platform">The Unix flavour (<see cref="NativePlatform.Current"/>; tests pass an unknown
    /// one).</param>
    internal PeerStore(string folder, uint? owner, NativePlatform platform, bool convertOlder = false)
        : this(folder, owner, platform, IdentityLock.DefaultWait, convertOlder)
    {
    }

    /// <param name="lockWait">How long a write waits for <see cref="IdentityLock"/> (tests pass zero: one
    /// try).</param>
    internal PeerStore(
        string folder, uint? owner, NativePlatform platform, TimeSpan lockWait, bool convertOlder = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        this.folder = folder;
        this.owner = owner;
        this.platform = platform;
        this.lockWait = lockWait;
        this.convertOlder = convertOlder;
    }

    /// <summary>Whether this store converts a file of version 1 or 2 (the constructor's switch).</summary>
    public bool ConvertsOlder => convertOlder;

    /// <summary>Called with the file name before <c>peers.json</c> or a copy of it is written (tests let it throw to
    /// stand for a disk that refuses the write).</summary>
    internal Action<string>? BeforeWrite { get; set; }

    /// <summary>Called with the file name after <c>peers.json</c> or a copy of it was written (tests let it throw to
    /// stand for a program that ends there).</summary>
    internal Action<string>? AfterWrite { get; set; }

    /// <summary>How many tries for the lock found it held by another holder.</summary>
    internal int LockBusyCount => Volatile.Read(ref lockBusyCount);

    /// <summary>The fixed text with which a store that does not convert refuses its folder as it is now, or null when
    /// it may be used (always null for a store that converts). "The peer file is gone." when this store has seen a file
    /// and there is none now; otherwise what <see cref="FolderCheck"/> found. It only reads, and may run beside the
    /// store's other calls.</summary>
    public string? Refusal()
    {
        if (convertOlder)
        {
            return null;
        }

        FolderFinding found = FolderCheck.Find(folder, owner, platform);
        return found.HasContactsFile == false && seen is not null ? Gone : found.Refusal;
    }

    /// <summary>To be called before the folder is opened, that is before <see cref="KeyStore.LoadOrCreate"/>: throws
    /// <see cref="IdentityException"/> with a fixed text, having created and changed nothing, when this store may not
    /// use the folder (<see cref="Refusal"/>) and, for a store that converts, when the folder or <c>peers.json</c>
    /// itself is unsafe, damaged or of a newer version.</summary>
    public void CheckBeforeOpen()
    {
        ThrowIfRefused();
        if (convertOlder)
        {
            FolderFinding found = FolderCheck.Find(folder, owner, platform);
            if (found.HasContactsFile is null)
            {
                throw new IdentityException(found.Refusal ?? Invalid);
            }
        }
    }

    /// <summary>The book of <paramref name="own"/> with the stored peers; empty when there is no file yet. Throws
    /// <see cref="IdentityException"/> when the file is not valid, or is not a regular owner-only file (a link, a
    /// folder, a FIFO or device, another owner, or a mode that grants group or others any access), or when the data
    /// folder is a link or owned by another user (<see cref="OwnerOnlyFile"/>): the peer book is the trust
    /// anchor. A store that does not convert also throws for a folder it refuses (<see cref="Refusal"/>), as every
    /// other call does. A load that finds no file makes this a store that has seen none:
    /// <see cref="LoadIfChanged"/> and
    /// <see cref="Change"/> no longer refuse the missing file then.</summary>
    public PeerBook Load(PublicIdentity own)
    {
        ArgumentNullException.ThrowIfNull(own);
        ThrowIfRefused();
        FileStamp stamp = FileStamp.Of(Path.Combine(folder, FileName));
        byte[]? bytes = ReadOrNull();
        PeerBook book = ParseOwn(own, bytes);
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
        ThrowIfRefused();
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

        PeerBook book = ParseOwn(own, bytes);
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
        using PeerLock held = LockForChange(lockWait);
        Write(held.For(this), book);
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
    /// past the wait, and as <see cref="Save"/> does for a refused folder; a store that does not convert then creates
    /// no folder and no lock file.</summary>
    public PeerLock LockForChange(TimeSpan wait)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(wait, TimeSpan.Zero);
        ThrowIfRefused();
        OwnerOnlyFile.PrepareFolder(folder, owner, platform);
        IdentityLock held = AcquireLock(wait);
        try
        {
            // Again under the lock: the folder can have changed while this waited.
            ThrowIfRefused();
            return new PeerLock(this, held);
        }
        catch
        {
            held.Dispose();
            throw;
        }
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
        ThrowIfRefused();
        byte[]? bytes = ReadOrNull();
        if (bytes is null && seen is not null)
        {
            throw new IdentityException(Gone);
        }

        PeerBook book = ParseOwn(own, bytes);
        change(book);
        Write(taken, book);
        return book;
    }

    /// <summary>Brings the folder to version 3 under the lock <paramref name="held"/>, for Verdict's start: a file of
    /// version 1 or 2 is copied and then written anew with the same contacts, marks and removed names; a folder with
    /// keys, no file and no sign of earlier contacts gets an empty file, which never replaces one that appeared
    /// meanwhile. A file of version 3 is left alone. Returns the book on disk afterwards, or null for a folder
    /// that lost its contacts file and for a store that does not convert. Throws as <see cref="Load"/> does, and
    /// <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when a write fails; the old file is then
    /// as it was.</summary>
    public PeerBook? Convert(PeerLock held, PublicIdentity own)
    {
        ArgumentNullException.ThrowIfNull(held);
        ArgumentNullException.ThrowIfNull(own);
        IdentityLock taken = held.For(this);
        if (!convertOlder)
        {
            return null;
        }

        byte[]? bytes = ReadOrNull();
        if (bytes is null)
        {
            if (seen is not null)
            {
                throw new IdentityException(Gone);
            }

            if (FolderCheck.Find(folder, owner, platform).State
                is not (FolderState.NeedsUpdate or FolderState.NewFolder))
            {
                return null;
            }

            PeerBook empty = new(own);
            try
            {
                Write(taken, empty, overwrite: false);
                return empty;
            }
            catch (IOException)
            {
                // A writer without the lock may have put a file there: that one counts.
                bytes = ReadOrNull();
                if (bytes is null)
                {
                    throw;
                }
            }
        }

        PeerBook book = Parse(own, bytes, out int version);
        if (version != Version)
        {
            Write(taken, book);
        }

        return book;
    }

    /// <summary>The bytes of a contacts file without contacts, for the first start on a new folder.</summary>
    internal static byte[] EmptyFile()
    {
        return Serialize(new PeerBook(FolderCheck.NoIdentity()));
    }

    /// <summary>The bytes of <c>peers.json</c> in a folder the caller has checked, or null when there is no file;
    /// nothing is created or changed.</summary>
    internal static byte[]? ReadBytes(string folder, uint? owner, NativePlatform platform)
    {
        return OwnerOnlyFile.ReadOrNull(
            Path.Combine(folder, FileName), "The peer file", 1, MaxFileBytes, Invalid, owner, platform);
    }

    private void ThrowIfRefused()
    {
        if (Refusal() is string refusal)
        {
            throw new IdentityException(refusal);
        }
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

    /// <summary>The book of the bytes just read (none: an empty book). The file can have changed since the folder was
    /// checked, so a store that does not convert refuses an older version here as well.</summary>
    private PeerBook ParseOwn(PublicIdentity own, byte[]? bytes)
    {
        if (bytes is null)
        {
            return new PeerBook(own);
        }

        PeerBook book = Parse(own, bytes, out int version);
        return convertOlder || version == Version ? book : throw new IdentityException(NeedsUpdate);
    }

    internal static PeerBook Parse(PublicIdentity own, byte[] bytes, out int version)
    {
        PeerBook book = new(own);
        List<(PublicIdentity Peer, string? Verified)> entries = [];
        List<RemovedPeer> removed = [];
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 4 });
            JsonElement root = document.RootElement;
            version = VersionOf(root);
            if (version is < 1 or > Version
                || !root.TryGetProperty("peers", out JsonElement peers)
                || peers.ValueKind != JsonValueKind.Array)
            {
                throw new IdentityException(Invalid);
            }

            foreach (JsonElement entry in peers.EnumerateArray())
            {
                entries.Add(version == 1 ? (ParseCard(entry), null) : ParseEntry(entry));
            }

            if (version >= 2)
            {
                removed = ParseRemoved(root);
            }
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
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

    private static byte[] Serialize(PeerBook book)
    {
        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", Version);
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

        return buffer.ToArray();
    }

    private void Write(IdentityLock held, PeerBook book, bool overwrite = true)
    {
        byte[] bytes = Serialize(book);
        if (bytes.LongLength > MaxFileBytes)
        {
            // A read would refuse such a file, so the old one stays.
            throw new IdentityException(Invalid);
        }

        KeepOlder(held, Path.Combine(folder, FileName));
        WriteFile(held, FileName, bytes, overwrite);
        seen = bytes;
        seenStamp = FileStamp.Of(Path.Combine(folder, FileName));
    }

    private void WriteFile(IdentityLock held, string fileName, byte[] bytes, bool overwrite)
    {
        BeforeWrite?.Invoke(fileName);
        held.Write(fileName, bytes, overwrite);
        AfterWrite?.Invoke(fileName);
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

        return PeerCard.Parse(TextOf(card));
    }

    /// <summary>One entry of version 2 or 3: exactly <c>card</c> (a string) and <c>verified</c> (a string or null),
    /// each once.</summary>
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

        return (ParseCard(card.Value), flag.ValueKind == JsonValueKind.String ? TextOf(flag) : null);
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

    /// <summary>Before a write over a <c>peers.json</c> of version 1 or 2: copies it owner-only to
    /// <c>peers.v1.json</c> or <c>peers.v2.json</c>, never over an existing copy.</summary>
    private void KeepOlder(IdentityLock held, string path)
    {
        if (!OwnerOnlyFile.Exists(path))
        {
            return;
        }

        byte[] bytes = ReadFile(path);
        string copy;
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 4 });
            switch (VersionOf(document.RootElement))
            {
                case 1:
                    copy = Version1FileName;
                    break;
                case 2:
                    copy = Version2FileName;
                    break;
                default:
                    return;
            }
        }
        catch (Exception error) when (error is JsonException or IdentityException)
        {
            // Not an older file: nothing to keep (Load refused it, or it was never there).
            return;
        }

        if (!OwnerOnlyFile.Exists(Path.Combine(folder, copy)))
        {
            WriteFile(held, copy, bytes, overwrite: false);
        }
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
