using System.Security.Cryptography;
using Verdict.Core.Identity;
using Verdict.Native;

namespace Verdict.Identity;

/// <summary>Reads and writes one JSON file of the data folder the way <see cref="PeerStore"/> keeps
/// <c>peers.json</c>: the folder is checked (and created 0700 for a write), the file is read through
/// <see cref="OwnerOnlyFile.Read"/> (a link, a non-regular file, another owner or a mode wider than 0600 are
/// refused on the open handle) and written under the <see cref="IdentityLock"/> to a temp file with a random name,
/// owner-only from creation, then moved over the file. It remembers what it last read or wrote, so its store can tell
/// that another program changed the file. Not thread-safe.</summary>
internal sealed class JsonFile
{
    private readonly string folder;
    private readonly string fileName;
    private readonly string path;
    private readonly string what;
    private readonly string invalid;
    private readonly long maxBytes;
    private readonly uint? owner;
    private readonly NativePlatform platform;

    /// <summary>The SHA-256 of the bytes last read or written; null when there was no file.</summary>
    private byte[]? seen;

    /// <summary>Size and write time of the file as last read or written.</summary>
    private FileStamp seenStamp;

    /// <param name="what">"The request file", …: the start of each fixed message.</param>
    public JsonFile(string folder, string fileName, string what, long maxBytes, uint? owner, NativePlatform platform)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        this.folder = folder;
        this.fileName = fileName;
        path = Path.Combine(folder, fileName);
        this.what = what;
        invalid = what + " is not valid.";
        this.maxBytes = maxBytes;
        this.owner = owner;
        this.platform = platform;
    }

    /// <summary>"&lt;what&gt; is not valid.": the message for a bad size, shape or version.</summary>
    public string Invalid => invalid;

    /// <summary>The cheap check: true when size or write time differ from the file last read or written, or a file
    /// is there or missing unlike then. Never a reason to skip the reading before a save.</summary>
    public bool LooksChanged => FileStamp.Of(path) != seenStamp;

    /// <summary>The file's bytes, or null when there is no file.</summary>
    public byte[]? ReadOrNull()
    {
        if (OwnerOnlyFile.Exists(folder))
        {
            OwnerOnlyFile.PrepareFolder(folder, owner, platform);
        }

        if (!OwnerOnlyFile.Exists(path))
        {
            return null;
        }

        return OwnerOnlyFile.Read(path, what, 1, maxBytes, invalid, owner, platform);
    }

    /// <summary>As <see cref="ReadOrNull"/>, but without a look at the folder, which the caller has checked: nothing in
    /// it is created or changed.</summary>
    public byte[]? PeekOrNull()
    {
        return OwnerOnlyFile.ReadOrNull(path, what, 1, maxBytes, invalid, owner, platform);
    }

    /// <summary>Reads the file, passes its bytes (null: no file) to <paramref name="apply"/> and remembers them
    /// unless that throws.</summary>
    public void Load(Action<byte[]?> apply)
    {
        FileStamp stamp = FileStamp.Of(path);
        byte[]? bytes = ReadOrNull();
        apply(bytes);
        seen = bytes is null ? null : SHA256.HashData(bytes);
        seenStamp = stamp;
    }

    /// <summary>As <see cref="Load"/>, but only when the bytes differ from those remembered; returns whether they do.
    /// Throws <see cref="IdentityException"/> "&lt;what&gt; is gone." when a file was there and is not any more.
    /// </summary>
    public bool LoadIfChanged(Action<byte[]?> apply)
    {
        FileStamp stamp = FileStamp.Of(path);
        byte[]? bytes = ReadOrNull();
        if (bytes is null)
        {
            return seen is null ? false : throw new IdentityException(what + " is gone.");
        }

        byte[] hash = SHA256.HashData(bytes);
        if (seen is not null && hash.AsSpan().SequenceEqual(seen))
        {
            seenStamp = stamp;
            return false;
        }

        apply(bytes);
        seen = hash;
        seenStamp = stamp;
        return true;
    }

    /// <summary>Notes that there is no file now, so <see cref="LooksChanged"/> is false until one is there; what was
    /// last read or written stays known.</summary>
    public void NoteMissing()
    {
        seenStamp = default;
    }

    /// <summary>Makes the next <see cref="LoadIfChanged"/> read the file as new; it still knows that a file was
    /// there.</summary>
    public void Forget()
    {
        if (seen is not null)
        {
            seen = [];
            seenStamp = default;
        }
    }

    /// <summary>Takes the identity lock for one write of the store itself, creating the folder if missing.</summary>
    public IdentityLock Lock()
    {
        OwnerOnlyFile.PrepareFolder(folder, owner, platform);
        return IdentityLock.Acquire(folder, owner, platform, IdentityLock.DefaultWait, null);
    }

    /// <summary>The lock inside <paramref name="held"/>, which must be of this file's folder.</summary>
    public IdentityLock LockOf(PeerStore.PeerLock held)
    {
        ArgumentNullException.ThrowIfNull(held);
        return held.In(folder);
    }

    /// <summary>Throws the invalid message when <paramref name="bytes"/> are over the file's limit.</summary>
    public void CheckSize(byte[] bytes)
    {
        if (bytes.LongLength > maxBytes)
        {
            throw new IdentityException(invalid);
        }
    }

    public void Write(IdentityLock held, byte[] bytes)
    {
        CheckSize(bytes);
        OwnerOnlyFile.PrepareFolder(folder, owner, platform);
        held.Write(fileName, bytes, overwrite: true);
        seen = SHA256.HashData(bytes);
        seenStamp = FileStamp.Of(path);
    }

    /// <summary>Removes the file (nothing happens when there is none).</summary>
    public void Delete()
    {
        File.Delete(path);
        seen = null;
        seenStamp = default;
    }
}
