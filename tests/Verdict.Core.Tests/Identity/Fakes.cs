using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Cryptography;
using Verdict.Core.Identity;
using Verdict.Identity;

namespace Verdict.Core.Tests.Identity;

/// <summary>Fixed random bytes: SHA-256 of a seed and a running block number, so each call differs, two sources
/// with the same seed give the same bytes, and every run is the same.</summary>
internal sealed class FixedRandomSource : IRandomSource
{
    private readonly byte seed;
    private int block;

    public FixedRandomSource(byte seed)
    {
        this.seed = seed;
    }

    public byte[] GetBytes(int count)
    {
        byte[] bytes = new byte[count];
        int filled = 0;
        while (filled < count)
        {
            block++;
            byte[] hash = SHA256.HashData([seed, (byte)block, (byte)(block >> 8), (byte)(block >> 16)]);
            int take = Math.Min(hash.Length, count - filled);
            hash.AsSpan(0, take).CopyTo(bytes.AsSpan(filled));
            filled += take;
        }

        return bytes;
    }
}

/// <summary>Keys that claim one signing key but sign with another (a "mismatched key"), or that answer every
/// agreement with an all-zero secret.</summary>
internal sealed class LyingKeys : IIdentityKeys
{
    private readonly IIdentityKeys claimed;
    private readonly IIdentityKeys signer;
    private readonly bool zeroSecret;

    public LyingKeys(IIdentityKeys claimed, IIdentityKeys signer, bool zeroSecret = false)
    {
        this.claimed = claimed;
        this.signer = signer;
        this.zeroSecret = zeroSecret;
    }

    public byte[] SigningKey => claimed.SigningKey;

    public byte[] SealingKey => claimed.SealingKey;

    public byte[] Sign(byte[] data)
    {
        return signer.Sign(data);
    }

    public byte[] Agree(byte[] peerSealingKey)
    {
        return zeroSecret ? new byte[32] : claimed.Agree(peerSealingKey);
    }
}

/// <summary>A fresh temp folder per test, deleted on dispose.</summary>
internal sealed class TempFolder : IDisposable
{
    public TempFolder()
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "verdict-identity-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}

/// <summary>Instances with fixed keys (one seed each) and the curve and envelope they use.</summary>
internal static class Instances
{
    public static readonly BouncyCurve25519 Curve = new();

    public static readonly Envelope Envelope = new(Curve);

    public static InstanceKeys Keys(byte seed)
    {
        return InstanceKeys.Generate(Curve, new FixedRandomSource(seed));
    }

    /// <summary>The book of <paramref name="own"/> holding <paramref name="peers"/> (named peer-1, peer-2,
    /// …).</summary>
    public static PeerBook Book(InstanceKeys own, params InstanceKeys[] peers)
    {
        PeerBook book = new(own.Identity("own"));
        for (int i = 0; i < peers.Length; i++)
        {
            book.Add(peers[i].Identity("peer-" + (i + 1)));
        }

        return book;
    }

    public static byte[] Bytes(byte start, int count = 32)
    {
        byte[] bytes = new byte[count];
        for (int i = 0; i < count; i++)
        {
            bytes[i] = (byte)(start + i);
        }

        return bytes;
    }
}

/// <summary>Special files for the "not a regular file" refusals.</summary>
internal static class SpecialFiles
{
    public static readonly TimeSpan ProcessExitLimit = TimeSpan.FromSeconds(10);

    /// <summary>Makes a FIFO with <c>mkfifo</c> (macOS and Linux), waiting for it within
    /// <see cref="ProcessExitLimit"/>.</summary>
    public static void MakeFifo(string path)
    {
        ProcessStartInfo start = new("mkfifo") { UseShellExecute = false };
        start.ArgumentList.Add(path);
        using Process process = Process.Start(start)!;
        if (!process.WaitForExit(ProcessExitLimit))
        {
            process.Kill();
            Assert.Fail($"mkfifo did not exit within {ProcessExitLimit.TotalSeconds} s.");
        }

        Assert.Equal(0, process.ExitCode);
    }

    /// <summary>Makes a Unix domain socket file at <paramref name="path"/> (macOS and Linux) and returns the bound
    /// socket, which the caller disposes. A socket path is limited to about 100 bytes (104 on macOS), so it is bound in
    /// a new short temp folder and then moved to <paramref name="path"/> (a rename keeps the socket file).</summary>
    public static Socket MakeSocket(string path)
    {
        DirectoryInfo shortFolder = Directory.CreateTempSubdirectory("vs-");
        Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            string bound = Path.Combine(shortFolder.FullName, "s");
            socket.Bind(new UnixDomainSocketEndPoint(bound));
            File.Move(bound, path);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
        finally
        {
            shortFolder.Delete(recursive: true);
        }
    }
}
