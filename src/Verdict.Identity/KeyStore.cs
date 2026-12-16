using System.Security.Cryptography;
using Verdict.Core.Identity;

namespace Verdict.Identity;

/// <summary>Keeps the instance's keys in a data folder (docs/identity.md): <c>signing.key</c> and
/// <c>sealing.key</c>, 32 raw bytes each. On macOS and Linux the folder is 0700 and each key file is created 0600
/// (never wider, not even for a moment). A data folder that is a link, not a folder or owned by another user, and a
/// key file that is a link, a folder, a FIFO or device, owned by another user, grants group or other any access or is
/// not exactly 32 bytes are refused and left as they are, each checked on its open handle
/// (<see cref="OwnerOnlyFile"/>). On Windows the files get the user profile's default ACL.</summary>
public sealed class KeyStore
{
    public const string SigningFile = "signing.key";

    public const string SealingFile = "sealing.key";

    private const UnixFileMode OwnerFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly ICurve25519 curve;
    private readonly IRandomSource random;
    private readonly uint? owner;
    private readonly NativePlatform platform;

    public KeyStore(ICurve25519 curve, IRandomSource random)
        : this(curve, random, NativeFile.EffectiveUser(), NativePlatform.Current)
    {
    }

    /// <param name="owner">The uid that must own the folder and key files (the process's effective uid; tests pass
    /// another one); null on Windows.</param>
    /// <param name="platform">The Unix flavour (<see cref="NativePlatform.Current"/>; tests pass an unknown
    /// one).</param>
    internal KeyStore(ICurve25519 curve, IRandomSource random, uint? owner, NativePlatform platform)
    {
        ArgumentNullException.ThrowIfNull(curve);
        ArgumentNullException.ThrowIfNull(random);
        this.curve = curve;
        this.random = random;
        this.owner = owner;
        this.platform = platform;
    }

    /// <summary>Loads the keys from <paramref name="folder"/>, creating each missing key file with new random
    /// bytes (and the folder, if missing).</summary>
    public InstanceKeys LoadOrCreate(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        OwnerOnlyFile.PrepareFolder(folder, owner, platform);
        byte[] signing = LoadOrCreateKey(Path.Combine(folder, SigningFile));
        byte[] sealing = LoadOrCreateKey(Path.Combine(folder, SealingFile));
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

    private byte[] LoadOrCreateKey(string path)
    {
        if (OwnerOnlyFile.Exists(path))
        {
            return LoadKey(path);
        }

        string temporary = path + ".new";
        File.Delete(temporary);
        byte[] key = random.GetBytes(InstanceKeys.PrivateKeyBytes);
        try
        {
            CreateOwnerOnly(temporary, key);
            File.Move(temporary, path, overwrite: false);
            return key;
        }
        catch (IOException) when (File.Exists(path))
        {
            File.Delete(temporary);
            CryptographicOperations.ZeroMemory(key);
            return LoadKey(path);
        }
    }

    private byte[] LoadKey(string path)
    {
        return OwnerOnlyFile.Read(
            path, "A key file", InstanceKeys.PrivateKeyBytes, InstanceKeys.PrivateKeyBytes,
            "A key file does not have 32 bytes.", owner, platform);
    }
}
