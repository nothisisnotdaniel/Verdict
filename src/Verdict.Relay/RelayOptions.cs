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

    /// <summary>Invites the relay holds at once (expired ones do not count).</summary>
    public int MaxInvites { get; set; } = 1000;

    /// <summary>Invites one client (an IPv4 address or an IPv6 /64) may have stored at once.</summary>
    public int ClientMaxInvites { get; set; } = 20;

    /// <summary>Invites one network (an IPv4 /24 or an IPv6 /48) may have stored at once.</summary>
    public int NetworkMaxInvites { get; set; } = 100;

    public int RequestsPerMinute { get; set; } = 120;

    /// <summary>Use the last <c>X-Forwarded-For</c> address, and only for connections from loopback.</summary>
    public bool TrustForwardedFor { get; set; }

    /// <summary>Folder for the daily SQLite copies; empty turns backups off.</summary>
    public string BackupFolder { get; set; } = "";

    public int BackupsKept { get; set; } = 7;

    /// <summary>Check the GitHub releases and update the executable (docs/relay.md, "Updates").</summary>
    public bool UpdatesEnabled { get; set; } = true;

    /// <summary><c>release</c>, <c>develop</c> or empty (the running build's channel); case does not matter.
    /// <see cref="RelaySettingsException"/> refuses any other value at start.</summary>
    public string UpdateChannel { get; set; } = "";

    public int UpdateIntervalHours { get; set; } = 24;

    /// <summary>The names besides <c>localhost</c>, <c>127.0.0.1</c> and <c>[::1]</c> a request's <c>Host</c> may
    /// carry (<see cref="HostCheck"/>); empty means loopback only. Each entry is a DNS name, a dotted IPv4 address
    /// or a bracketed IPv6 address (<see cref="IsHostName"/>); validation at start refuses any other.</summary>
    public List<string> HostNames { get; set; } = [];

    /// <summary>The start error line for a malformed <see cref="HostNames"/>; it never holds an entry.</summary>
    public const string HostNamesRule =
        "Relay setting HostNames must list host names without scheme, port or path.";

    /// <summary>Every numeric setting with its allowed range (inclusive): validation at start and the start error
    /// text both come from this table. No rule relates two settings.</summary>
    public static readonly IReadOnlyList<SettingRange> Ranges =
    [
        new(nameof(RetentionDays), 1, 3650, options => options.RetentionDays),
        new(nameof(UnclaimedRetentionDays), 1, 3650, options => options.UnclaimedRetentionDays),
        // The largest blob a Verdict instance sends.
        new(nameof(MaxBlobBytes), 1, 65536, options => options.MaxBlobBytes),
        new(nameof(MailboxMaxMessages), 1, int.MaxValue, options => options.MailboxMaxMessages),
        new(nameof(RequestsPerMinute), 1, int.MaxValue, options => options.RequestsPerMinute),
        new(nameof(BackupsKept), 1, int.MaxValue, options => options.BackupsKept),
        new(nameof(MaxInvites), 1, int.MaxValue, options => options.MaxInvites),
        new(nameof(ClientMaxInvites), 1, int.MaxValue, options => options.ClientMaxInvites),
        new(nameof(NetworkMaxInvites), 1, int.MaxValue, options => options.NetworkMaxInvites),
        new(nameof(MailboxMaxBytes), 1, long.MaxValue, options => options.MailboxMaxBytes),
        new(nameof(MaxTotalBytes), 1, long.MaxValue, options => options.MaxTotalBytes),
        new(nameof(ClientMaxBytes), 1, long.MaxValue, options => options.ClientMaxBytes),
        new(nameof(UnclaimedMaxBytes), 1, long.MaxValue, options => options.UnclaimedMaxBytes),
        // One hour to seven days, as the desktop's update interval.
        new(nameof(UpdateIntervalHours), 1, 168, options => options.UpdateIntervalHours),
    ];

    public TimeSpan Retention => TimeSpan.FromDays(RetentionDays);

    public TimeSpan UnclaimedRetention => TimeSpan.FromDays(UnclaimedRetentionDays);

    public TimeSpan UpdateInterval => TimeSpan.FromHours(UpdateIntervalHours);

    /// <summary>The channel <see cref="UpdateChannel"/> names; null for empty (the build's channel) or a value
    /// <see cref="IsChannel"/> refuses.</summary>
    public Updates.UpdateChannel? ChannelSetting => ChannelOf(UpdateChannel);

    /// <summary>True for the values <see cref="UpdateChannel"/> allows: empty, <c>release</c> or <c>develop</c>,
    /// in any case.</summary>
    public static bool IsChannel(string value)
    {
        return value.Length == 0 || ChannelOf(value) is not null;
    }

    /// <summary>True for a well-formed <see cref="HostNames"/> entry: a DNS name (labels of 1 to 63 letters, digits
    /// or <c>-</c>, not starting or ending with <c>-</c>, 253 characters at most, no trailing dot), an IPv4 address
    /// in dotted form, or a bracketed IPv6 address. A scheme, port, path, wildcard or space is refused.</summary>
    public static bool IsHostName(string? entry)
    {
        if (string.IsNullOrEmpty(entry))
        {
            return false;
        }

        if (entry.StartsWith('[') && entry.EndsWith(']'))
        {
            string inner = entry[1..^1];
            return !inner.Contains('%', StringComparison.Ordinal)
                && System.Net.IPAddress.TryParse(inner, out System.Net.IPAddress? address)
                && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6;
        }

        return entry.Length <= 253 && entry.Split('.').All(IsLabel);
    }

    private static bool IsLabel(string label)
    {
        return label.Length is >= 1 and <= 63
            && label[0] != '-'
            && label[^1] != '-'
            && label.All(character => char.IsAsciiLetterOrDigit(character) || character == '-');
    }

    private static Updates.UpdateChannel? ChannelOf(string value)
    {
        if (string.Equals(value, "release", StringComparison.OrdinalIgnoreCase))
        {
            return Updates.UpdateChannel.Release;
        }

        if (string.Equals(value, "develop", StringComparison.OrdinalIgnoreCase))
        {
            return Updates.UpdateChannel.Develop;
        }

        return null;
    }

    public string ResolvedDataFolder()
    {
        if (string.IsNullOrWhiteSpace(DataFolder))
        {
            return Path.Combine(AppContext.BaseDirectory, "data");
        }

        return Path.GetFullPath(DataFolder, AppContext.BaseDirectory);
    }
}

/// <summary>One numeric setting of <see cref="RelayOptions"/> and its allowed range (inclusive).</summary>
internal sealed class SettingRange
{
    private readonly Func<RelayOptions, long> read;

    public SettingRange(string name, long minimum, long maximum, Func<RelayOptions, long> read)
    {
        Name = name;
        Minimum = minimum;
        Maximum = maximum;
        this.read = read;
    }

    public string Name { get; }

    public long Minimum { get; }

    public long Maximum { get; }

    public bool Allows(RelayOptions options)
    {
        long value = read(options);
        return value >= Minimum && value <= Maximum;
    }

    /// <summary>The start error line; it never holds the configured value.</summary>
    public string Rule()
    {
        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"Relay setting {Name} must be from {Minimum} to {Maximum}.");
    }
}
