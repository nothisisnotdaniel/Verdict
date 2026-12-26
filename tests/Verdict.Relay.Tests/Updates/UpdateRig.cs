using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Verdict.Relay.Updates;

namespace Verdict.Relay.Tests.Updates;

/// <summary>A relay with the update fakes: its own data folder, an executable folder holding a fake
/// <c>verdict-relay[.exe]</c> and <c>appsettings.json</c>, the fake clock, GitHub, install, restarter and
/// log.</summary>
internal sealed class UpdateRig : IDisposable
{
    public const string ReleasesUrl = "https://api.github.com/repos/nothisisnotdaniel/Verdict/releases?per_page=100";
    public const string DownloadBase = "https://github.com/nothisisnotdaniel/Verdict/releases/download/";

    public static readonly byte[] OldBytes = Encoding.UTF8.GetBytes("old relay executable");
    public static readonly byte[] OldPreviousBytes = Encoding.UTF8.GetBytes("an older relay kept for rollback");
    public static readonly byte[] SettingsBytes = Encoding.UTF8.GetBytes("{\"Relay\": {}}\n");

    // Declared before the host, disposed after it.
    private readonly TempFolder data = new();
    private readonly TempFolder bin = new();

    public UpdateRig(string runtime = RelayInstalls.RuntimeLinuxX64, string version = "1.2.0+abc123")
    {
        Install = new FakeInstall { RuntimeId = runtime, Version = version };
        Install.ExecutablePath = Path.Combine(bin.Path, RelayInstalls.ExecutableName(runtime));
        File.WriteAllBytes(Exe, OldBytes);
        File.WriteAllBytes(Path.Combine(bin.Path, "appsettings.json"), SettingsBytes);
        File.WriteAllBytes(Previous, OldPreviousBytes);
    }

    public FakeTimeProvider Clock { get; } = Relays.Clock();

    public FakeGitHub GitHub { get; } = new();

    public FakeInstall Install { get; }

    public FakeRestarter Restarter { get; } = new();

    public LogCapture Logs { get; } = new();

    public RelayHost? Host { get; private set; }

    public string DataFolder => data.Path;

    public string ExecutableFolder => bin.Path;

    public string Exe => Install.ExecutablePath;

    public string Previous => Path.Combine(
        bin.Path,
        Path.GetFileNameWithoutExtension(Exe) + ".previous" + Path.GetExtension(Exe));

    /// <summary>Where a failed update whose undo failed too keeps the older rollback copy (job 1007).</summary>
    public string Older => Path.Combine(
        bin.Path,
        Path.GetFileNameWithoutExtension(Exe) + ".older" + Path.GetExtension(Exe));

    public string WorkFolder => Path.Combine(bin.Path, RelayUpdateService.WorkFolderName);

    public string Runtime => Install.RuntimeId!;

    public RelayHost Start(Dictionary<string, string?>? settings = null)
    {
        Host = new RelayHost(data, Clock, settings, services =>
        {
            services.AddSingleton<IRelayInstall>(Install);
            services.AddSingleton<IRelayRestarter>(Restarter);
            services.AddSingleton<ILoggerProvider>(Logs);
            services.AddHttpClient(RelayUpdateService.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => GitHub);
        });
        return Host;
    }

    /// <summary>Sets the update service's move hook: every move is <c>File.Move</c> except those whose
    /// (source, target) pair <paramref name="fails"/> accepts, which throw <see cref="IOException"/>. Call it
    /// after <see cref="Start"/> and before the first check.</summary>
    public void FailMoves(Func<string, string, bool> fails)
    {
        RelayUpdateService service = Host!.Services.GetServices<IHostedService>()
            .OfType<RelayUpdateService>().Single();
        service.MoveFile = (source, target) =>
        {
            if (fails(source, target))
            {
                throw new IOException("move refused");
            }

            File.Move(source, target);
        };
    }

    public static string ArchiveName(string version, string runtime)
    {
        return "verdict-relay-" + version + "-" + runtime + RelayInstalls.ArchiveExtension(runtime);
    }

    public static string Download(string version, string name)
    {
        return DownloadBase + "v" + version + "/" + name;
    }

    public static byte[] NewBytes(string version)
    {
        return Encoding.UTF8.GetBytes("new relay executable " + version);
    }

    /// <summary>A relay archive as release.yml packs it: a folder <c>verdict-relay-&lt;v&gt;-&lt;rid&gt;</c> with the
    /// executable and appsettings.json (and the entries given in <paramref name="entries"/> instead, when
    /// set).</summary>
    public static byte[] Archive(string version, string runtime, Dictionary<string, byte[]>? entries = null)
    {
        string folder = "verdict-relay-" + version + "-" + runtime;
        entries ??= new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [folder + "/" + RelayInstalls.ExecutableName(runtime)] = NewBytes(version),
            [folder + "/appsettings.json"] = Encoding.UTF8.GetBytes("{\"Relay\": {\"RetentionDays\": 1}}"),
        };
        using MemoryStream output = new();
        if (runtime == RelayInstalls.RuntimeWinX64)
        {
            using (ZipArchive zip = new(output, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (KeyValuePair<string, byte[]> entry in entries)
                {
                    using Stream stream = zip.CreateEntry(entry.Key).Open();
                    stream.Write(entry.Value);
                }
            }

            return output.ToArray();
        }

        using (GZipStream gzip = new(output, CompressionMode.Compress, leaveOpen: true))
        using (TarWriter tar = new(gzip, TarEntryFormat.Pax, leaveOpen: true))
        {
            tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, folder + "/"));
            foreach (KeyValuePair<string, byte[]> entry in entries)
            {
                PaxTarEntry file = new(TarEntryType.RegularFile, entry.Key)
                {
                    DataStream = new MemoryStream(entry.Value),
                };
                tar.WriteEntry(file);
            }
        }

        return output.ToArray();
    }

    public static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    /// <summary>The release list JSON (GitHub's field names) for the given releases.</summary>
    public static byte[] ReleaseJson(params FakeRelease[] releases)
    {
        object[] items = releases.Select(release => (object)new Dictionary<string, object>
        {
            ["tag_name"] = release.Tag,
            ["draft"] = release.Draft,
            ["prerelease"] = release.Prerelease,
            ["html_url"] = "https://github.com/nothisisnotdaniel/Verdict/releases/tag/" + release.Tag,
            ["assets"] = release.Assets.Select(name => new Dictionary<string, object>
            {
                ["name"] = name,
                ["browser_download_url"] = "https://example.invalid/" + name,
            }).ToArray(),
        }).ToArray();
        return JsonSerializer.SerializeToUtf8Bytes(items);
    }

    /// <summary>Publishes release <paramref name="version"/> for this rig's runtime with a good archive and a
    /// SHA256SUMS that also lists the other files of a release; returns the archive.</summary>
    public byte[] Publish(string version = "1.3.0", bool prerelease = false)
    {
        byte[] archive = Archive(version, Runtime);
        string name = ArchiveName(version, Runtime);
        string sums = Hash(Encoding.UTF8.GetBytes("app")) + "  verdict-" + version + "-osx-arm64.tar.gz\n"
            + Hash(archive) + "  " + name + "\n"
            + Hash(Encoding.UTF8.GetBytes("vpk")) + "  VerdictDesktop-" + version + "-full.nupkg\n";
        PublishFiles(version, prerelease, archive, Encoding.UTF8.GetBytes(sums));
        return archive;
    }

    /// <summary>Lists the release (with the archive and SHA256SUMS as assets) and serves the two files.</summary>
    public void PublishFiles(string version, bool prerelease, byte[] archive, byte[] sums)
    {
        string name = ArchiveName(version, Runtime);
        GitHub.Serve(ReleasesUrl, ReleaseJson(
            new FakeRelease(
                "v" + version,
                prerelease,
                ["verdict-" + version + "-osx-arm64.tar.gz", name, "SHA256SUMS"])));
        GitHub.Serve(Download(version, name), archive);
        GitHub.Serve(Download(version, "SHA256SUMS"), sums);
    }

    /// <summary>Every file of a folder (relative path, bytes), for byte-identical checks. Files are read with
    /// shared access, so the snapshot also works while the relay holds <c>relay.db</c> open.</summary>
    public static Dictionary<string, byte[]> Snapshot(string folder)
    {
        return Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .ToDictionary(
                file => Path.GetRelativePath(folder, file).Replace('\\', '/'),
                ReadShared,
                StringComparer.Ordinal);
    }

    /// <summary>The bytes of a file another handle may hold open for writing. File.ReadAllBytes allows only
    /// read sharing, which Windows refuses while SQLite holds the database open with write access; reading with
    /// read, write and delete sharing does not conflict with that handle (SQLite's byte-range locks lie at
    /// 1 GiB in the database file, beyond these small files, and a shared lock never blocks a read).</summary>
    private static byte[] ReadShared(string file)
    {
        using FileStream stream = new(
            file,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using MemoryStream copy = new();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>Advances to the first check and waits until it logged its outcome.</summary>
    public string FirstCheck()
    {
        Clock.Advance(RelayUpdateService.FirstCheck);
        return NextOutcome(0);
    }

    /// <summary>Waits until the update log holds more than <paramref name="before"/> outcome lines and returns the
    /// newest.</summary>
    public string NextOutcome(int before)
    {
        Wait.Until(() => Outcomes().Count > before, "an update outcome line in the log");
        return Outcomes()[^1];
    }

    public IReadOnlyList<string> Outcomes()
    {
        return Logs.Updates.Where(IsOutcome).ToArray();
    }

    public void Dispose()
    {
        Host?.Dispose();
        bin.Dispose();
        data.Dispose();
    }

    private static bool IsOutcome(string line)
    {
        return line.StartsWith("Update check:", StringComparison.Ordinal)
            || line.StartsWith("Updated ", StringComparison.Ordinal)
            || line.StartsWith("Update failed:", StringComparison.Ordinal);
    }
}

/// <summary>One release of the fake list.</summary>
internal sealed class FakeRelease
{
    public FakeRelease(string tag, bool prerelease, IReadOnlyList<string> assets, bool draft = false)
    {
        Tag = tag;
        Prerelease = prerelease;
        Assets = assets;
        Draft = draft;
    }

    public string Tag { get; }

    public bool Prerelease { get; }

    public bool Draft { get; }

    public IReadOnlyList<string> Assets { get; }
}
