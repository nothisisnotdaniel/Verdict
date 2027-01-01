using System.Security.Cryptography;
using Verdict.Core.Identity;
using Verdict.Native;

namespace Verdict.Identity;

/// <summary>Keeps the instance's keys in a data folder (docs/identity.md): <c>signing.key</c> and
/// <c>sealing.key</c>, 32 raw bytes each. On macOS and Linux the folder is 0700 and each key file is created 0600
/// (never wider, not even for a moment). A data folder that is a link, not a folder or owned by another user, and a
/// key file that is a link, a folder, a FIFO or device, owned by another user, grants group or other any access or is
/// not exactly 32 bytes are refused and left as they are, each checked on its open handle
/// (<see cref="OwnerOnlyFile"/>). On Windows the files get the user profile's default ACL. A missing key file is
/// created under <see cref="IdentityLock"/>, through a temp file with a random name, so two programs that start on
/// one empty folder at the same moment end with the same keys; loading existing keys takes no lock. On a new folder the
/// empty contacts file (<see cref="PeerStore"/>) is written first, in the same hold of the lock, so keys without a
/// contacts file always come from an older version.</summary>
public sealed class KeyStore
{
    public const string SigningFile = "signing.key";

    public const string SealingFile = "sealing.key";

    private const UnixFileMode OwnerFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly ICurve25519 curve;
    private readonly IRandomSource random;
    private readonly uint? owner;
    private readonly NativePlatform platform;
    private readonly TimeSpan lockWait;
    private int lockBusyCount;

    public KeyStore(ICurve25519 curve, IRandomSource random)
        : this(curve, random, NativeFile.EffectiveUser(), NativePlatform.Current)
    {
    }

    /// <param name="owner">The uid that must own the folder and key files (the process's effective uid; tests pass
    /// another one); null on Windows.</param>
    /// <param name="platform">The Unix flavour (<see cref="NativePlatform.Current"/>; tests pass an unknown
    /// one).</param>
    internal KeyStore(ICurve25519 curve, IRandomSource random, uint? owner, NativePlatform platform)
        : this(curve, random, owner, platform, IdentityLock.DefaultWait)
    {
    }

    /// <param name="lockWait">How long the creation of a key waits for <see cref="IdentityLock"/> (tests pass
    /// zero: one try).</param>
    internal KeyStore(
        ICurve25519 curve, IRandomSource random, uint? owner, NativePlatform platform, TimeSpan lockWait)
    {
        ArgumentNullException.ThrowIfNull(curve);
        ArgumentNullException.ThrowIfNull(random);
        this.curve = curve;
        this.random = random;
        this.owner = owner;
        this.platform = platform;
        this.lockWait = lockWait;
    }

    /// <summary>Called with the file name before each file is written (tests let it throw).</summary>
    internal Action<string>? BeforeWrite { get; set; }

    /// <summary>Called with the file name after each file was written (tests let it throw to stand for a program that
    /// ends there).</summary>
    internal Action<string>? AfterWrite { get; set; }

    /// <summary>How many tries for the lock found it held by another holder.</summary>
    internal int LockBusyCount => Volatile.Read(ref lockBusyCount);

    /// <summary>Loads the keys from <paramref name="folder"/>, creating each missing key file with new random
    /// bytes (and the folder, if missing), and the empty contacts file before them on a new folder. Throws
    /// <see cref="IdentityException"/>
    /// "The data folder is in use by another program." when a key must be created and the lock stays held past
    /// the wait limit; nothing is written then.</summary>
    public InstanceKeys LoadOrCreate(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        OwnerOnlyFile.PrepareFolder(folder, owner, platform);
        string signingPath = Path.Combine(folder, SigningFile);
        string sealingPath = Path.Combine(folder, SealingFile);
        byte[] signing;
        byte[] sealing;
        if (OwnerOnlyFile.Exists(signingPath) && OwnerOnlyFile.Exists(sealingPath))
        {
            // Both are there, each moved into place whole: no lock for a load.
            signing = LoadKey(signingPath);
            sealing = LoadKey(sealingPath);
        }
        else
        {
            using IdentityLock held = IdentityLock.Acquire(
                folder, owner, platform, lockWait, () => Interlocked.Increment(ref lockBusyCount));
            FolderFinding found = FolderCheck.Find(folder, owner, platform);
            if (found.State == FolderState.NewFolder && found.HasContactsFile == false)
            {
                WriteEmptyContacts(held, Path.Combine(folder, PeerStore.FileName));
            }

            signing = LoadOrCreateKey(held, signingPath, SigningFile);
            sealing = LoadOrCreateKey(held, sealingPath, SealingFile);
        }

        try
        {
            return new InstanceKeys(curve, signing, sealing);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(signing);
            CryptographicOperations.ZeroMemory(sealing);
        }
    }

    /// <summary>Writes <paramref name="bytes"/> to a new file that is owner-only from the start (0600 on Unix);
    /// throws <see cref="IOException"/> when the file already exists.</summary>
    internal static void CreateOwnerOnly(string path, byte[] bytes)
    {
        FileStreamOptions options = new()
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.WriteThrough,
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = OwnerFile;
        }

        using FileStream stream = new(path, options);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }

    /// <summary>Under the lock: the key of another creator that came first, or a new one.</summary>
    private byte[] LoadOrCreateKey(IdentityLock held, string path, string fileName)
    {
        if (OwnerOnlyFile.Exists(path))
        {
            return LoadKey(path);
        }

        byte[] key = random.GetBytes(InstanceKeys.PrivateKeyBytes);
        try
        {
            Write(held, fileName, key);
            return key;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(key);
            throw;
        }
    }

    private void WriteEmptyContacts(IdentityLock held, string path)
    {
        try
        {
            Write(held, PeerStore.FileName, PeerStore.EmptyFile());
        }
        catch (IOException) when (OwnerOnlyFile.Exists(path))
        {
            // A writer without the lock put a contacts file there meanwhile: that one stays.
        }
    }

    private void Write(IdentityLock held, string fileName, byte[] bytes)
    {
        BeforeWrite?.Invoke(fileName);
        held.Write(fileName, bytes, overwrite: false);
        AfterWrite?.Invoke(fileName);
    }

    private byte[] LoadKey(string path)
    {
        return OwnerOnlyFile.Read(
            path, "A key file", InstanceKeys.PrivateKeyBytes, InstanceKeys.PrivateKeyBytes,
            "A key file does not have 32 bytes.", owner, platform);
    }
}
