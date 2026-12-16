namespace Verdict.Relay;

/// <summary>The <c>Relay</c> section of appsettings.json (docs/relay.md lists every setting).</summary>
internal sealed class RelayOptions
{
    public const string Section = "Relay";

    /// <summary>Folder of the SQLite file; empty means <c>data</c> next to the executable.</summary>
    public string DataFolder { get; set; } = "";

    public int RetentionDays { get; set; } = 30;

    public int MaxBlobBytes { get; set; } = 65536;

    public int MailboxMaxMessages { get; set; } = 1000;

    public long MailboxMaxBytes { get; set; } = 10L * 1024 * 1024;

    /// <summary>Bytes all mailboxes together may hold on disk (expired messages count until the purge).</summary>
    public long MaxTotalBytes { get; set; } = 1024L * 1024 * 1024;

    /// <summary>Bytes the messages of one client (an IPv4 address or an IPv6 /64) may hold, expired or not, until the
    /// purge.</summary>
    public long ClientMaxBytes { get; set; } = 64L * 1024 * 1024;

    /// <summary>Bytes all unclaimed mailboxes together may hold (a mailbox is claimed by its first signed
    /// request).</summary>
    public long UnclaimedMaxBytes { get; set; } = 256L * 1024 * 1024;

    /// <summary>Days the messages of an unclaimed mailbox are kept before the purge deletes them.</summary>
    public int UnclaimedRetentionDays { get; set; } = 7;

    public int RequestsPerMinute { get; set; } = 120;

    /// <summary>Use the last <c>X-Forwarded-For</c> address, and only for connections from loopback.</summary>
    public bool TrustForwardedFor { get; set; }

    /// <summary>Folder for the daily SQLite copies; empty turns backups off.</summary>
    public string BackupFolder { get; set; } = "";

    public int BackupsKept { get; set; } = 7;

    public TimeSpan Retention => TimeSpan.FromDays(RetentionDays);

    public TimeSpan UnclaimedRetention => TimeSpan.FromDays(UnclaimedRetentionDays);

    public string ResolvedDataFolder()
    {
        if (string.IsNullOrWhiteSpace(DataFolder))
        {
            return Path.Combine(AppContext.BaseDirectory, "data");
        }

        return Path.GetFullPath(DataFolder, AppContext.BaseDirectory);
    }
}
