using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using Verdict.Core.Identity;
using Verdict.Native;

namespace Verdict.Identity;

/// <summary>The lock on the identity files of one data folder (docs/identity.md, "Two apps, one folder"): whoever
/// holds <c>identity.lock</c> exclusively may create a key file or write <c>peers.json</c>, <c>requests.json</c>,
/// <c>outbox.json</c>, <c>settings.json</c>, their one-time copies, <c>commit.json</c> and <c>invites.json</c>; every
/// other holder, in this process or another one, waits. The lock is on the open file (<c>flock</c> on macOS and
/// Linux, no sharing on Windows), so it ends when its holder disposes it or its process ends; the file itself is
/// created owner-only, stays empty and is never deleted. It is opened without following a link, and a link, anything
/// but a regular file and a file of another user are refused on the open handle with a fixed
/// <see cref="IdentityException"/>. Reading needs no lock: every write goes to a temp file with a random name and is
/// moved over the file in one step.</summary>
internal sealed class IdentityLock : IDisposable
{
    public const string FileName = "identity.lock";

    /// <summary>The message when the lock stays held past the wait limit.</summary>
    public const string InUse = "The data folder is in use by another program.";

    /// <summary>The end of every temp file name: <c>&lt;file&gt;.&lt;32 hex digits&gt;.tmp</c>.</summary>
    public const string TemporaryEnding = ".tmp";

    /// <summary>The temp file name of versions before the lock: <c>&lt;file&gt;.new</c>.</summary>
    public const string OldTemporaryEnding = ".new";

    /// <summary>The random part of a temp file name: 16 random bytes as 32 lower-case hex digits.</summary>
    public const int TemporaryHexDigits = 32;

    /// <summary>How long a write waits for another holder before it gives up.</summary>
    public static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(10);

    private const string What = "The lock file";

    private const UnixFileMode OwnerFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private static readonly TimeSpan RetryPause = TimeSpan.FromMilliseconds(20);

    /// <summary>The files written under the lock; a leftover temp file of any of them is removed by the next
    /// write.</summary>
    private static readonly string[] LockedFiles =
    [
        KeyStore.SigningFile,
        KeyStore.SealingFile,
        PeerStore.FileName,
        PeerStore.Version1FileName,
        PeerStore.Version2FileName,
        RequestStore.FileName,
        .. Enumerable.Range(1, RequestStore.Version - 1).Select(RequestStore.CopyFileName),
        FileOutboxStore.FileName,
        SettingsStore.FileName,
        SettingsStore.Version1FileName,
        SettingsStore.Version2FileName,
        SettingsStore.Version3FileName,
        RequestCommit.FileName,
        InviteMarkers.FileName,
    ];

    private readonly string folder;
    private readonly SafeFileHandle handle;

    private IdentityLock(string folder, SafeFileHandle handle)
    {
        this.folder = folder;
        this.handle = handle;
    }

    /// <summary>Takes the lock of <paramref name="folder"/> (which must exist), trying again until
    /// <paramref name="wait"/> has passed since the first try; zero means one try. Throws
    /// <see cref="IdentityException"/> <see cref="InUse"/> when it is still held then.</summary>
    /// <param name="busy">Called after each try that found the lock held (the stores count them).</param>
    public static IdentityLock Acquire(
        string folder, uint? owner, NativePlatform platform, TimeSpan wait, Action? busy)
    {
        string path = Path.Combine(folder, FileName);
        Stopwatch watch = Stopwatch.StartNew();
        while (true)
        {
            SafeFileHandle? taken = TryTake(path, owner, platform, ownerOnly: false);
            if (taken is not null)
            {
                return new IdentityLock(folder, taken);
            }

            busy?.Invoke();
            if (watch.Elapsed >= wait)
            {
                throw new IdentityException(InUse);
            }

            Thread.Sleep(RetryPause);
        }
    }

    /// <summary>One try for the lock file <paramref name="fileName"/> of a <see cref="FolderLock"/>; null when it is
    /// held. Unlike <c>identity.lock</c>, a lock file that others may open is refused.</summary>
    public static IdentityLock? TryOnce(string folder, string fileName, uint? owner, NativePlatform platform)
    {
        SafeFileHandle? taken = TryTake(Path.Combine(folder, fileName), owner, platform, ownerOnly: true);
        return taken is null ? null : new IdentityLock(folder, taken);
    }

    /// <summary>True when <paramref name="name"/> is a temp file name of <paramref name="fileName"/>:
    /// <c>&lt;file&gt;.&lt;32 lower-case hex digits&gt;.tmp</c>.</summary>
    public static bool IsTemporaryOf(string fileName, string name)
    {
        int length = fileName.Length + 1 + TemporaryHexDigits + TemporaryEnding.Length;
        if (name.Length != length
            || !name.StartsWith(fileName + ".", StringComparison.Ordinal)
            || !name.EndsWith(TemporaryEnding, StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char c in name.AsSpan(fileName.Length + 1, TemporaryHexDigits))
        {
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Writes <paramref name="bytes"/> to <paramref name="fileName"/> in the locked folder: first removes
    /// every leftover temp file of an earlier crash, then writes a new temp file (random name, created new and
    /// owner-only) and moves it to the file in one step. With <paramref name="overwrite"/> false an existing file
    /// makes the move fail. Whatever happens, the temp file is gone afterwards.</summary>
    public void Write(string fileName, byte[] bytes, bool overwrite)
    {
        RemoveLeftovers();
        string? temporary = null;
        try
        {
            temporary = WriteTemporary(fileName, bytes);
            File.Move(temporary, Path.Combine(folder, fileName), overwrite);
        }
        finally
        {
            if (temporary is not null)
            {
                RemoveQuietly(temporary);
            }
        }
    }

    /// <summary>Writes <paramref name="bytes"/> to a new temp file of <paramref name="fileName"/> and returns its
    /// path: <c>&lt;file&gt;.&lt;32 hex digits&gt;.tmp</c> with 16 random bytes from
    /// <see cref="RandomNumberGenerator"/>, so no other program can know or pre-create the name; created new (an
    /// existing file or link fails) and owner-only (0600 on Unix). A failed write removes what it created.</summary>
    internal string WriteTemporary(string fileName, byte[] bytes)
    {
        string random = RandomNumberGenerator.GetHexString(TemporaryHexDigits, lowercase: true);
        string temporary = Path.Combine(folder, fileName + "." + random + TemporaryEnding);
        try
        {
            KeyStore.CreateOwnerOnly(temporary, bytes);
            return temporary;
        }
        catch
        {
            RemoveQuietly(temporary);
            throw;
        }
    }

    public void Dispose()
    {
        NativeFile.Unlock(handle);
        handle.Dispose();
    }

    /// <summary>Removes the temp files a crashed write left: the random names of this version and the
    /// <c>&lt;file&gt;.new</c> of earlier ones. Safe under the lock: no other writer has a temp file now.</summary>
    private void RemoveLeftovers()
    {
        foreach (string file in Directory.EnumerateFiles(folder, "*" + TemporaryEnding))
        {
            string name = Path.GetFileName(file);
            if (LockedFiles.Any(locked => IsTemporaryOf(locked, name)))
            {
                File.Delete(file);
            }
        }

        foreach (string locked in LockedFiles)
        {
            string old = Path.Combine(folder, locked + OldTemporaryEnding);
            if (File.Exists(old))
            {
                File.Delete(old);
            }
        }
    }

    private static void RemoveQuietly(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The write's own failure is the one to report; the next write removes the file.
        }
    }

    /// <summary>The locked handle, or null when another holder has the lock.</summary>
    private static SafeFileHandle? TryTake(string path, uint? owner, NativePlatform platform, bool ownerOnly)
    {
        SafeFileHandle? opened = Open(path, platform, out bool held);
        if (held)
        {
            return null;
        }

        if (opened is null)
        {
            Create(path);
            opened = Open(path, platform, out held);
            if (held)
            {
                return null;
            }
        }

        if (opened is null)
        {
            throw new IdentityException(What + " could not be opened.");
        }

        try
        {
            NativeFileFacts facts = NativeFile.Describe(opened, platform);
            if (facts.Kind == NativeFileKind.Link)
            {
                throw new IdentityException(What + " is a link.");
            }

            if (facts.Kind != NativeFileKind.Regular)
            {
                throw new IdentityException(What + " is not a regular file.");
            }

            if (owner is not null && facts.Owner != owner)
            {
                throw new IdentityException(What + " is owned by another user.");
            }

            if (ownerOnly
                && !OperatingSystem.IsWindows()
                && (File.GetUnixFileMode(opened) & OwnerOnlyFile.GroupOrOther) != 0)
            {
                throw new IdentityException(What + " grants access to group or others.");
            }

            if (!OperatingSystem.IsWindows() && !NativeFile.TryLock(opened, platform))
            {
                opened.Dispose();
                return null;
            }

            return opened;
        }
        catch (Exception error)
        {
            opened.Dispose();
            if (error is IdentityException)
            {
                throw;
            }

            if (error is PlatformNotSupportedException or IOException)
            {
                throw new IdentityException(What + " could not be checked.");
            }

            throw;
        }
    }

    /// <summary>Opens the lock file without following a link; null when nothing is there. On Windows the open
    /// itself is the lock (no sharing) and creates a missing file; <paramref name="held"/> is true when another
    /// holder has it open.</summary>
    private static SafeFileHandle? Open(string path, NativePlatform platform, out bool held)
    {
        held = false;
        try
        {
            return OperatingSystem.IsWindows()
                ? NativeFile.TryOpenUnshared(path, out held)
                : NativeFile.TryOpen(path, platform);
        }
        catch (PlatformNotSupportedException)
        {
            throw new IdentityException(What + " could not be checked.");
        }
        catch (LinkException)
        {
            throw new IdentityException(What + " is a link.");
        }
        catch (IOException)
        {
            throw new IdentityException(What + " could not be opened.");
        }
    }

    /// <summary>Creates the empty lock file owner-only (0600 on Unix); another creator may win, which is fine.
    /// CreateNew never follows a link, so a dangling link is not written through.</summary>
    private static void Create(string path)
    {
        FileStreamOptions options = new()
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.ReadWrite | FileShare.Delete,
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = OwnerFile;
        }

        try
        {
            using FileStream stream = new(path, options);
        }
        catch (IOException)
        {
            // Something is there now (another creator, or what Open refuses next).
        }
    }
}
