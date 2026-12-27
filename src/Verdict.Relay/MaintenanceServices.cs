using System.Globalization;
using Microsoft.Extensions.Options;

namespace Verdict.Relay;

/// <summary>Deletes expired messages (those of unclaimed mailboxes after <c>UnclaimedRetentionDays</c>), stale
/// nonces and the claims of mailboxes with no signed request for <c>RetentionDays</c> and no message, at start and
/// every 24 h.</summary>
internal sealed class PurgeService : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromHours(24);

    private readonly IMailboxStore store;
    private readonly TimeProvider time;
    private readonly RelayOptions options;
    private readonly ILogger<PurgeService> log;

    public PurgeService(
        IMailboxStore store,
        TimeProvider time,
        IOptions<RelayOptions> options,
        ILogger<PurgeService> log)
    {
        this.store = store;
        this.time = time;
        this.options = options.Value;
        this.log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(Every, time);
        do
        {
            try
            {
                DateTimeOffset now = time.GetUtcNow();
                PurgeResult result = store.Purge(now - options.Retention, now - options.UnclaimedRetention, now);
                log.LogInformation(
                    "Purge removed {Messages} expired messages, {Nonces} stale nonces and {Claims} stale claims",
                    result.Messages,
                    result.Nonces,
                    result.Claims);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                log.LogError("Purge failed: {Error}", error.GetType().Name);
            }
        }
        while (await Tick(timer, stoppingToken));
    }

    internal static async Task<bool> Tick(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}

/// <summary>With a backup folder set: a SQLite copy (<c>VACUUM INTO</c>) at start when the newest copy is a day old
/// or missing, then every 24 h; keeps the newest <c>BackupsKept</c> copies.</summary>
internal sealed class BackupService : BackgroundService
{
    public const string Prefix = "relay-backup-";
    private static readonly TimeSpan Every = TimeSpan.FromHours(24);

    private readonly IMailboxStore store;
    private readonly TimeProvider time;
    private readonly RelayOptions options;
    private readonly ILogger<BackupService> log;

    public BackupService(
        IMailboxStore store,
        TimeProvider time,
        IOptions<RelayOptions> options,
        ILogger<BackupService> log)
    {
        this.store = store;
        this.time = time;
        this.options = options.Value;
        this.log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(options.BackupFolder))
        {
            return;
        }

        string folder = Path.GetFullPath(options.BackupFolder, AppContext.BaseDirectory);
        using PeriodicTimer timer = new(Every, time);
        bool first = true;
        do
        {
            try
            {
                Directory.CreateDirectory(folder);
                if (!first || NewestAge(folder) is not { } age || age >= Every)
                {
                    WriteBackup(folder);
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                log.LogError("Backup failed: {Error}", error.GetType().Name);
            }

            first = false;
        }
        while (await PurgeService.Tick(timer, stoppingToken));
    }

    private void WriteBackup(string folder)
    {
        string stamp = time.GetUtcNow().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        string file = Path.Combine(folder, Prefix + stamp + ".db");
        if (File.Exists(file))
        {
            return;
        }

        store.Backup(file);
        List<string> copies = Copies(folder);
        foreach (string old in copies.Take(Math.Max(0, copies.Count - Math.Max(1, options.BackupsKept))))
        {
            File.Delete(old);
        }

        int kept = Math.Min(copies.Count, Math.Max(1, options.BackupsKept));
        log.LogInformation("Backup written; {Kept} copies kept", kept);
    }

    private TimeSpan? NewestAge(string folder)
    {
        string? newest = Copies(folder).LastOrDefault();
        if (newest is null)
        {
            return null;
        }

        string stamp = Path.GetFileNameWithoutExtension(newest)[Prefix.Length..];
        if (!DateTimeOffset.TryParseExact(
            stamp,
            "yyyyMMdd'T'HHmmss'Z'",
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal,
            out DateTimeOffset written))
        {
            return null;
        }

        return time.GetUtcNow() - written;
    }

    /// <summary>The copies in the folder, oldest first (the names sort by time).</summary>
    private static List<string> Copies(string folder)
    {
        List<string> copies = Directory.GetFiles(folder, Prefix + "*.db").ToList();
        copies.Sort(StringComparer.Ordinal);
        return copies;
    }
}

/// <summary>Deletes expired invites at start and every minute, so a card nobody took is gone at most a minute after
/// its 60 minutes.</summary>
internal sealed class InviteSweepService : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    private readonly IMailboxStore store;
    private readonly TimeProvider time;
    private readonly ILogger<InviteSweepService> log;

    public InviteSweepService(IMailboxStore store, TimeProvider time, ILogger<InviteSweepService> log)
    {
        this.store = store;
        this.time = time;
        this.log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(Every, time);
        do
        {
            try
            {
                store.SweepInvites(time.GetUtcNow());
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                log.LogError("Invite sweep failed: {Error}", error.GetType().Name);
            }
        }
        while (await PurgeService.Tick(timer, stoppingToken));
    }
}
