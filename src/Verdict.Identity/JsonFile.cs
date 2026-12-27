using Verdict.Core.Identity;
using Verdict.Native;

namespace Verdict.Identity;

/// <summary>Reads and writes one JSON file of the data folder the way <see cref="PeerStore"/> keeps
/// <c>peers.json</c>: the folder is checked (and created 0700 for a write), the file is read through
/// <see cref="OwnerOnlyFile.Read"/> (a link, a non-regular file, another owner or a mode wider than 0600 are
/// refused on the open handle) and written to <c>&lt;file&gt;.new</c> owner-only from creation, then moved over the
/// file.</summary>
internal sealed class JsonFile
{
    private readonly string folder;
    private readonly string path;
    private readonly string what;
    private readonly string invalid;
    private readonly long maxBytes;
    private readonly uint? owner;
    private readonly NativePlatform platform;

    /// <param name="what">"The request file", …: the start of each fixed message.</param>
    public JsonFile(string folder, string fileName, string what, long maxBytes, uint? owner, NativePlatform platform)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        this.folder = folder;
        path = Path.Combine(folder, fileName);
        this.what = what;
        invalid = what + " is not valid.";
        this.maxBytes = maxBytes;
        this.owner = owner;
        this.platform = platform;
    }

    /// <summary>"&lt;what&gt; is not valid.": the message for a bad size, shape or version.</summary>
    public string Invalid => invalid;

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

    public void Write(byte[] bytes)
    {
        if (bytes.LongLength > maxBytes)
        {
            throw new IdentityException(invalid);
        }

        OwnerOnlyFile.PrepareFolder(folder, owner, platform);
        string temporary = path + ".new";
        File.Delete(temporary);
        KeyStore.CreateOwnerOnly(temporary, bytes);
        File.Move(temporary, path, overwrite: true);
    }
}
