namespace Verdict.Relay.Tests;

/// <summary>AC-7: retention cut-off in GET, the purge at start and every 24 h, and the retention setting.</summary>
public sealed class RetentionTests
{
    [Fact]
    public async Task GetSkipsMessagesOlderThanTheRetentionEvenBeforeAPurge()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        Wait.Until(() => host.Store.PurgeCount == 1, "the purge at start");
        TimeSpan retention = TimeSpan.FromDays(30);
        Add(host, [1], Relays.Start - retention + TimeSpan.FromSeconds(1));
        Add(host, [2], Relays.Start - retention);
        Add(host, [3], Relays.Start - retention - TimeSpan.FromSeconds(1));

        List<(string Id, DateTimeOffset ReceivedAt, byte[] Blob)> listed = await Relays.ListAsync(host, Relays.Ann, 1);

        Assert.Equal([[(byte)2], [(byte)1]], listed.Select(message => message.Blob));
        Assert.Equal(3, Relays.CountMessages(host.DatabaseFile));
    }

    [Fact]
    public async Task RetentionDaysSettingChangesTheCutOff()
    {
        using TempFolder folder = new();
        Dictionary<string, string?> settings = new(StringComparer.Ordinal) { ["Relay:RetentionDays"] = "2" };
        using RelayHost host = new(folder, Relays.Clock(), settings);
        Add(host, [1], Relays.Start - TimeSpan.FromDays(2));
        Add(host, [2], Relays.Start - TimeSpan.FromDays(2) - TimeSpan.FromSeconds(1));

        List<(string Id, DateTimeOffset ReceivedAt, byte[] Blob)> listed = await Relays.ListAsync(host, Relays.Ann, 1);

        Assert.Equal([(byte)1], Assert.Single(listed).Blob);
    }

    [Fact]
    public void PurgeAtStartDeletesExpiredMessages()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        Wait.Until(() => host.Store.PurgeCount == 1, "the purge at start");
        Add(host, [1], Relays.Start - TimeSpan.FromDays(31));
        Add(host, [2], Relays.Start);

        host.Restart();
        Wait.Until(() => host.Store.PurgeCount == 1, "the purge at the restart");

        Assert.Equal([[(byte)2]], Relays.AllBlobs(host.DatabaseFile));
    }

    [Fact]
    public async Task PurgeEvery24HoursDeletesExpiredMessagesAndStaleNonces()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        Wait.Until(() => host.Store.PurgeCount == 1, "the purge at start");
        Add(host, [1], Relays.Start - TimeSpan.FromDays(30) + TimeSpan.FromHours(23));
        Add(host, [2], Relays.Start - TimeSpan.FromDays(30) + TimeSpan.FromHours(25));
        await Relays.ListAsync(host, Relays.Ann, 1);
        Assert.Equal(1, Relays.CountNonces(host.DatabaseFile));

        host.Clock.Advance(TimeSpan.FromHours(24));
        Wait.Until(() => host.Store.PurgeCount == 2, "the purge after 24 h");

        Assert.Equal([[(byte)2]], Relays.AllBlobs(host.DatabaseFile));
        Assert.Equal(0, Relays.CountNonces(host.DatabaseFile));
    }

    private static void Add(RelayHost host, byte[] blob, DateTimeOffset receivedAt)
    {
        Assert.NotNull(host.Store.TryAdd(
            Relays.Ann.Mailbox,
            blob,
            null,
            receivedAt,
            DateTimeOffset.MinValue,
            int.MaxValue,
            long.MaxValue,
            long.MaxValue,
            long.MaxValue,
            long.MaxValue,
            out _));
    }
}
