using System.Security.Cryptography;
using Verdict.Core.Identity;

namespace Verdict.Identity;

/// <summary>Keeps the instance's keys in a data folder (docs/identity.md): <c>signing.key</c> and
/// <c>sealing.key</c>, 32 raw bytes each. On macOS and Linux the folder is 0700 and each key file is created 0600
/// (never wider, not even for a moment); a key file that grants group or other any access, is a link, or is not
/// exactly 32 bytes is refused and left as it is. On Windows the files get the user profile's default ACL.</summary>
public sealed class KeyStore
{
    public const string SigningFile = "signing.key";

    public const string SealingFile = "sealing.key";

    private const UnixFileMode OwnerFolder = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const UnixFileMode OwnerFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private const UnixFileMode GroupOrOther = UnixFileMode.GroupRead | UnixFileMode.GroupWrite
        | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private readonly ICurve25519 curve;
    private readonly IRandomSource random;

    public KeyStore(ICurve25519 curve, IRandomSource random)
    {
        ArgumentNullException.ThrowIfNull(curve);
        ArgumentNullException.ThrowIfNull(random);
        this.curve = curve;
        this.random = random;
    }

    /// <summary>Loads the keys from <paramref name="folder"/>, creating each missing key file with new random
    /// bytes (and the folder, if missing).</summary>
    public InstanceKeys LoadOrCreate(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        PrepareFolder(folder);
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

    /// <summary>Creates the folder 0700, or narrows an existing one to 0700 (it holds no key yet when it is
    /// wider).</summary>
    internal static void PrepareFolder(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
            return;
        }

        if (!Directory.Exists(folder))
        {
            Directory.CreateDirectory(folder, OwnerFolder);
        }

        if ((File.GetUnixFileMode(folder) & GroupOrOther) != 0)
        {
            File.SetUnixFileMode(folder, OwnerFolder);
        }
    }

    private byte[] LoadOrCreateKey(string path)
    {
        if (File.Exists(path) || new FileInfo(path).LinkTarget is not null)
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

    private static byte[] LoadKey(string path)
    {
        FileInfo file = new(path);
        if (file.LinkTarget is not null)
        {
            throw new IdentityException("A key file is a link.");
        }

        if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) & GroupOrOther) != 0)
        {
            throw new IdentityException("A key file grants access to group or others.");
        }

        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length != InstanceKeys.PrivateKeyBytes)
        {
            throw new IdentityException("A key file does not have 32 bytes.");
        }

        byte[] key = new byte[InstanceKeys.PrivateKeyBytes];
        stream.ReadExactly(key);
        return key;
    }
}
