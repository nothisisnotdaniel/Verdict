using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace Verdict.Relay.Updates;

/// <summary>Checks the GitHub releases 5 minutes after start and then every <c>UpdateIntervalHours</c>; on a newer
/// version of its channel it downloads the relay archive for its runtime, checks it against the release's
/// <c>SHA256SUMS</c>, replaces the executable (keeping the old one as <c>verdict-relay.previous[.exe]</c>) and asks
/// the <see cref="IRelayRestarter"/> to restart. A failure keeps the running version and the next interval checks
/// again. docs/relay.md, "Updates".</summary>
internal sealed class RelayUpdateService : BackgroundService
{
    public const string HttpClientName = "verdict-relay-updates";
    public const string WorkFolderName = ".update";
    public const string SumsName = "SHA256SUMS";
    public const long ListMaxBytes = 1024 * 1024;
    public const long SumsMaxBytes = 1024 * 1024;
    public const long ArchiveMaxBytes = 256L * 1024 * 1024;

    public static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(5);

    /// <summary>The only list request: the first 100 releases, newest first, without a token.</summary>
    public static readonly Uri ListUri =
        new("https://api.github.com/repos/nothisisnotdaniel/Verdict/releases?per_page=100");

    private const string DownloadBase = "https://github.com/nothisisnotdaniel/Verdict/releases/download/";

    private readonly IHttpClientFactory http;
    private readonly IRelayInstall install;
    private readonly IRelayRestarter restarter;
    private readonly TimeProvider time;
    private readonly RelayOptions options;
    private readonly ILogger<RelayUpdateService> log;
    private PeriodicTimer? first;

    public RelayUpdateService(
        IHttpClientFactory http,
        IRelayInstall install,
        IRelayRestarter restarter,
        TimeProvider time,
        IOptions<RelayOptions> options,
        ILogger<RelayUpdateService> log)
    {
        this.http = http;
        this.install = install;
        this.restarter = restarter;
        this.time = time;
        this.options = options.Value;
        this.log = log;
    }

    /// <summary>The file move <c>Replace</c> uses; tests set it to make a rename fail.</summary>
    internal Action<string, string> MoveFile { get; set; } = File.Move;

    /// <summary>Decides at start, before the host has started, so the first check's timer runs from the start
    /// instant: off, not possible, or a check in <see cref="FirstCheck"/>. A leftover work folder of an updatable
    /// build is deleted.</summary>
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        string? reason = install.CannotUpdateReason();
        if (reason is null)
        {
            DeleteWorkFolder(WorkFolder());
        }

        if (!options.UpdatesEnabled)
        {
            log.LogInformation("Updates are off.");
        }
        else if (reason is not null)
        {
            log.LogInformation("Updates are not possible for this build: {Reason}.", reason);
        }
        else
        {
            first = new PeriodicTimer(FirstCheck, time);
        }

        return base.StartAsync(cancellationToken);
    }

    public override void Dispose()
    {
        first?.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (first is null || !await PurgeService.Tick(first, stoppingToken))
        {
            return;
        }

        first.Dispose();

        // Made before the first request, so a test that saw the request can advance the clock by one interval.
        using PeriodicTimer every = new(options.UpdateInterval, time);
        do
        {
            if (await CheckAsync(stoppingToken))
            {
                return;
            }
        }
        while (await PurgeService.Tick(every, stoppingToken));
    }

    /// <summary>One check; true when the executable was replaced and a restart was asked.</summary>
    internal async Task<bool> CheckAsync(CancellationToken stoppingToken)
    {
        string running = install.ShownVersion();
        string work = WorkFolder();
        string updated;
        try
        {
            UpdateChannel build = install.BuildChannel();
            UpdateChannel channel = options.ChannelSetting ?? build;
            HttpClient client = http.CreateClient(HttpClientName);
            byte[] list = await ReadAsync(client, ListUri, ListMaxBytes, UpdateException.ListTooLarge, stoppingToken);
            Release? target = ReleaseList.Pick(
                ReleaseList.Parse(list),
                channel,
                RelayVersion.Parse(install.Version)!,
                build);
            if (target is null)
            {
                log.LogInformation(
                    "Update check: no newer version than {Version} on {Channel}.",
                    running,
                    RelayVersion.Name(channel));
                return false;
            }

            updated = await InstallAsync(client, target, work, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            DeleteWorkFolder(work);
            throw;
        }
        catch (Exception exception)
        {
            DeleteWorkFolder(work);
            log.LogWarning("Update failed: {Reason}; keeping {Version}.", Reason(exception), running);
            return false;
        }

        DeleteWorkFolder(work);
        log.LogInformation("Updated from {Old} to {New}, restarting.", running, updated);
        restarter.Restart();
        return true;
    }

    /// <summary>The one well-formed <c>&lt;64 hex&gt;  &lt;name&gt;</c> line of <paramref name="sums"/> for
    /// <paramref name="name"/>, as lower-case hex.</summary>
    internal static string HashFor(byte[] sums, string name)
    {
        string? hash = null;
        int count = 0;
        foreach (string raw in Encoding.UTF8.GetString(sums).Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.Length == 66 + name.Length
                && line[64] == ' '
                && line[65] == ' '
                && string.Equals(line[66..], name, StringComparison.Ordinal)
                && line[..64].All(char.IsAsciiHexDigit))
            {
                hash = line[..64].ToLowerInvariant();
                count++;
            }
        }

        if (count == 0)
        {
            throw new UpdateException(UpdateException.NoSumLine);
        }

        if (count > 1)
        {
            throw new UpdateException(UpdateException.TwoSumLines);
        }

        return hash!;
    }

    /// <summary>The fixed reason logged for an exception of a check; never the exception's own text.</summary>
    private static string Reason(Exception exception)
    {
        return exception switch
        {
            UpdateException update => update.Message,
            HttpRequestException => UpdateException.NetworkError,
            // HttpClient's own timeout (the stopping token is handled before).
            OperationCanceledException => UpdateException.NetworkError,
            IOException or UnauthorizedAccessException => UpdateException.NotSaved,
            // Any other error also keeps the running version and must not stop the relay.
            _ => UpdateException.Unexpected,
        };
    }

    /// <summary>Downloads, checks and puts the release's executable in place; returns its version.</summary>
    private async Task<string> InstallAsync(
        HttpClient client,
        Release target,
        string work,
        CancellationToken stoppingToken)
    {
        string runtime = install.RuntimeId!;
        string version = target.Version.Text;
        string archiveName = "verdict-relay-" + version + "-" + runtime + RelayInstalls.ArchiveExtension(runtime);
        if (!target.HasAsset(archiveName))
        {
            throw new UpdateException(UpdateException.NoArchive);
        }

        if (!target.HasAsset(SumsName))
        {
            throw new UpdateException(UpdateException.NoSums);
        }

        CreateWorkFolder(work);
        byte[] sums = await ReadAsync(
            client, Download(target, SumsName), SumsMaxBytes, UpdateException.SumsTooLarge, stoppingToken);
        string expected = HashFor(sums, archiveName);
        string archive = Path.Combine(work, archiveName);
        string actual = await SaveAsync(client, Download(target, archiveName), archive, stoppingToken);
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
        {
            throw new UpdateException(UpdateException.HashMismatch);
        }

        string executableName = RelayInstalls.ExecutableName(runtime);
        string fresh = Path.Combine(work, executableName);
        ArchiveReader.Extract(
            archive,
            runtime == RelayInstalls.RuntimeWinX64,
            "verdict-relay-" + version + "-" + runtime + "/" + executableName,
            fresh,
            ArchiveMaxBytes);
        Replace(install.ExecutablePath, fresh, work, executableName);
        return version;
    }

    /// <summary>Puts <paramref name="fresh"/> in place of <paramref name="executable"/>, which becomes
    /// <c>verdict-relay.previous[.exe]</c>. Renames only (a running executable can be renamed on every OS); any
    /// step that fails is undone, an older <c>.previous</c> file included. When the undo fails too, the older
    /// <c>.previous</c> file is kept as <c>verdict-relay.older[.exe]</c>; a successful swap deletes that
    /// file.</summary>
    private void Replace(string executable, string fresh, string work, string executableName)
    {
        string folder = Path.GetDirectoryName(executable)!;
        string previous = Path.Combine(
            folder,
            Path.GetFileNameWithoutExtension(executableName) + ".previous" + Path.GetExtension(executableName));
        string older = Path.Combine(
            folder,
            Path.GetFileNameWithoutExtension(executableName) + ".older" + Path.GetExtension(executableName));
        string kept = Path.Combine(work, "previous");
        bool hadPrevious = false;
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(fresh, File.GetUnixFileMode(executable) | UnixFileMode.UserExecute);
            }

            if (File.Exists(previous))
            {
                MoveFile(previous, kept);
                hadPrevious = true;
            }

            MoveFile(executable, previous);
            try
            {
                MoveFile(fresh, executable);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                try
                {
                    MoveFile(previous, executable);
                }
                catch (Exception undo) when (undo is IOException or UnauthorizedAccessException)
                {
                    string reason = hadPrevious && KeepOlder(kept, older)
                        ? UpdateException.OnlyPreviousOlderKept
                        : UpdateException.OnlyPrevious;
                    throw new UpdateException(reason, undo);
                }

                throw;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (hadPrevious && !File.Exists(previous))
            {
                MoveFile(kept, previous);
            }

            throw new UpdateException(UpdateException.NotReplaced, exception);
        }

        DeleteOlder(older);
    }

    /// <summary>Moves the older rollback copy out of the work folder to <paramref name="older"/>, replacing a
    /// left-over one; false (after a fixed warning) when that fails, and the copy goes with the work
    /// folder.</summary>
    private bool KeepOlder(string kept, string older)
    {
        try
        {
            if (File.Exists(older))
            {
                File.Delete(older);
            }

            MoveFile(kept, older);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            log.LogWarning(
                "Update: the older rollback copy cannot be moved next to verdict-relay.previous; "
                + "it is deleted with .update.");
            return false;
        }
    }

    /// <summary>After a successful swap the older rollback copy is no longer needed; a delete that fails is left
    /// for the next successful update.</summary>
    private static void DeleteOlder(string older)
    {
        try
        {
            if (File.Exists(older))
            {
                File.Delete(older);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Left for the next successful update, as a leftover work folder is.
        }
    }

    /// <summary>Makes the empty work folder: the check that the executable folder is writable, before any
    /// download.</summary>
    private static void CreateWorkFolder(string work)
    {
        try
        {
            DeleteWorkFolder(work);
            Directory.CreateDirectory(work);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException(UpdateException.NotWritable, exception);
        }
    }

    private static void DeleteWorkFolder(string work)
    {
        try
        {
            if (Directory.Exists(work))
            {
                Directory.Delete(work, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Left for the next check or start; a check makes it again before it downloads.
        }
    }

    private static Uri Download(Release release, string name)
    {
        // The tag matched vX.Y.Z(-develop.N) and the name is built here, so the URL needs no escaping.
        return new Uri(DownloadBase + release.Tag + "/" + name);
    }

    private string WorkFolder()
    {
        return Path.Combine(Path.GetDirectoryName(install.ExecutablePath) ?? "", WorkFolderName);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpClient client, Uri uri, long maxBytes, string tooLarge,
        CancellationToken stoppingToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("User-Agent", "verdict-relay/" + install.ShownVersion());
        request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
        HttpResponseMessage response = await client.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, stoppingToken);
        try
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new UpdateException(UpdateException.NotSuccess);
            }

            // Redirects to the download host are followed; one that left HTTPS is refused.
            if (response.RequestMessage?.RequestUri is { } final && final.Scheme != Uri.UriSchemeHttps)
            {
                throw new UpdateException(UpdateException.NotHttps);
            }

            if (response.Content.Headers.ContentLength > maxBytes)
            {
                throw new UpdateException(tooLarge);
            }

            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private async Task<byte[]> ReadAsync(HttpClient client, Uri uri, long maxBytes, string tooLarge,
        CancellationToken stoppingToken)
    {
        using HttpResponseMessage response = await SendAsync(client, uri, maxBytes, tooLarge, stoppingToken);
        using MemoryStream body = new();
        await CopyAsync(response, body, maxBytes, tooLarge, null, stoppingToken);
        return body.ToArray();
    }

    /// <summary>Downloads the archive to <paramref name="path"/> and returns its SHA-256 as lower-case hex.</summary>
    private async Task<string> SaveAsync(HttpClient client, Uri uri, string path, CancellationToken stoppingToken)
    {
        using HttpResponseMessage response = await SendAsync(
            client, uri, ArchiveMaxBytes, UpdateException.ArchiveTooLarge, stoppingToken);
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (FileStream file = new(path, FileMode.CreateNew, FileAccess.Write))
        {
            await CopyAsync(response, file, ArchiveMaxBytes, UpdateException.ArchiveTooLarge, hash, stoppingToken);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static async Task CopyAsync(HttpResponseMessage response, Stream target, long maxBytes, string tooLarge,
        IncrementalHash? hash, CancellationToken stoppingToken)
    {
        byte[] buffer = new byte[81920];
        long total = 0;
        await using Stream body = await response.Content.ReadAsStreamAsync(stoppingToken);
        while (true)
        {
            int read;
            try
            {
                read = await body.ReadAsync(buffer, stoppingToken);
            }
            catch (IOException exception)
            {
                throw new UpdateException(UpdateException.NetworkError, exception);
            }

            if (read == 0)
            {
                return;
            }

            total += read;
            if (total > maxBytes)
            {
                throw new UpdateException(tooLarge);
            }

            hash?.AppendData(buffer, 0, read);
            await target.WriteAsync(buffer.AsMemory(0, read), stoppingToken);
        }
    }
}
