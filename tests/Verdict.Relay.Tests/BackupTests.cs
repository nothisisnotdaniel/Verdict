namespace Verdict.Relay.Tests;

/// <summary>AC-8: the daily SQLite copy, how many are kept, and no file without a backup folder.</summary>
public sealed class BackupTests
{
    [Fact]
    public async Task BackupWritesACopyWithTheSameMessagesAndKeepsTheConfiguredNumber()
    {
        using TempFolder folder = new();
        string backups = Path.Combine(folder.Path, "backups");
        Dictionary<string, string?> settings = new(StringComparer.Ordinal)
        {
            ["Relay:BackupFolder"] = backups,
            ["Relay:BackupsKept"] = "2",
        };
        using RelayHost host = new(folder, Relays.Clock(), settings);
        Wait.Until(() => host.Store.BackupCount == 1, "the backup at start");
        await Relays.PostedIdAsync(host.Client, Relays.Ann.Mailbox, [1, 2, 3]);
        await Relays.PostedIdAsync(host.Client, Relays.Bob.Mailbox, [4]);

        host.Clock.Advance(TimeSpan.FromHours(24));
        Wait.Until(() => host.Store.BackupCount == 2, "the second backup");
        string newest = Copies(backups)[^1];

        Assert.Equal(Relays.AllBlobs(host.DatabaseFile), Relays.AllBlobs(newest));
        Assert.Equal(2, Relays.AllBlobs(newest).Count);

        host.Clock.Advance(TimeSpan.FromHours(24));
        Wait.Until(() => host.Store.BackupCount == 3, "the third backup");
        Wait.Until(() => Copies(backups).Length == 2, "the oldest copy deleted");
    }

    [Fact]
    public void RestartWithinADayOfTheLastCopyWritesNoNewOne()
    {
        using TempFolder folder = new();
        string backups = Path.Combine(folder.Path, "backups");
        Dictionary<string, string?> settings = new(StringComparer.Ordinal) { ["Relay:BackupFolder"] = backups };
        using RelayHost host = new(folder, Relays.Clock(), settings);
        Wait.Until(() => host.Store.BackupCount == 1, "the backup at start");

        host.Restart();
        Wait.Until(() => host.Store.PurgeCount == 1, "the purge at the restart");

        Assert.Single(Copies(backups));
    }

    [Fact]
    public void WithoutABackupFolderNoFileIsWritten()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        Wait.Until(() => host.Store.PurgeCount == 1, "the purge at start");

        host.Clock.Advance(TimeSpan.FromHours(24));
        Wait.Until(() => host.Store.PurgeCount == 2, "the purge after 24 h");

        Assert.Equal(0, host.Store.BackupCount);
        string[] files = Directory.GetFileSystemEntries(folder.Path, "*", SearchOption.AllDirectories)
            .Select(Path.GetFileName)
            .Where(name => name is not null)
            .Select(name => name!)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.All(files, name => Assert.StartsWith(SqliteMailboxStore.FileName, name, StringComparison.Ordinal));
    }

    private static string[] Copies(string folder)
    {
        string[] copies = Directory.GetFiles(folder, BackupService.Prefix + "*.db");
        Array.Sort(copies, StringComparer.Ordinal);
        return copies;
    }
}
