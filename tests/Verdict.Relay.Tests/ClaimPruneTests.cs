using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Verdict.Relay.Tests.Updates;

namespace Verdict.Relay.Tests;

/// <summary>Job 732: every signed request refreshes the mailbox's claim, and the purge prunes the claims of mailboxes
/// with no signed request for <c>RetentionDays</c> and no message (docs/relay.md, "Claimed mailboxes").</summary>
public sealed class ClaimPruneTests
{
    private static readonly TestKey Cid = new(21);
    private static readonly TestKey Dan = new(41);

    [Fact]
    public async Task SignedGetRefreshesTheClaimTime()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        await Relays.ListAsync(host, Relays.Ann, 1);
        Assert.Equal(Relays.Start, Relays.ClaimedAt(host.DatabaseFile, Relays.Ann.Mailbox));

        host.Clock.Advance(TimeSpan.FromHours(1));
        await Relays.ListAsync(host, Relays.Ann, 2);

        Assert.Equal(Relays.Start + TimeSpan.FromHours(1), Relays.ClaimedAt(host.DatabaseFile, Relays.Ann.Mailbox));
        Assert.Equal(1, Relays.CountClaims(host.DatabaseFile));
    }

    [Fact]
    public async Task SignedDeleteThatGets404RefreshesTheClaimTime()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        await Relays.ListAsync(host, Relays.Ann, 1);
        host.Clock.Advance(TimeSpan.FromHours(1));
        string path = "/mailboxes/" + Relays.Ann.Mailbox + "/messages/unknown";

        using HttpRequestMessage request = Relays.Ann.Signed(
            HttpMethod.Delete,
            path,
            host.Clock.GetUtcNow(),
            Nonces.Of(2));
        using HttpResponseMessage response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(Relays.Start + TimeSpan.FromHours(1), Relays.ClaimedAt(host.DatabaseFile, Relays.Ann.Mailbox));
        Assert.Equal(1, Relays.CountClaims(host.DatabaseFile));
    }

    [Fact]
    public async Task RequestThatGets401ChangesNoClaim()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        await Relays.ListAsync(host, Relays.Ann, 1);
        host.Clock.Advance(TimeSpan.FromHours(1));

        // Signed by Bob for Ann's mailbox: the signature does not match the mailbox key.
        using HttpRequestMessage request = Relays.Bob.Signed(
            HttpMethod.Get,
            "/mailboxes/" + Relays.Ann.Mailbox,
            host.Clock.GetUtcNow(),
            Nonces.Of(2));
        using HttpResponseMessage response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(Relays.Start, Relays.ClaimedAt(host.DatabaseFile, Relays.Ann.Mailbox));
        Assert.Equal(1, Relays.CountClaims(host.DatabaseFile));
    }

    [Fact]
    public void PurgePrunesOnlyOldClaimsWithoutMessages()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock(), Settings(("RetentionDays", "2")));
        Wait.Until(() => host.Store.PurgeCount == 1, "the purge at start");
        DateTimeOffset now = Relays.Start;
        DateTimeOffset cutOff = now - TimeSpan.FromDays(2);
        host.Store.Claim(Relays.Ann.Mailbox, cutOff);
        host.Store.Claim(Relays.Bob.Mailbox, cutOff - TimeSpan.FromMilliseconds(1));
        host.Store.Claim(Cid.Mailbox, now - TimeSpan.FromDays(3));
        Add(host, Cid.Mailbox, [1, 2, 3], now, null);

        PurgeResult result = host.Store.Purge(cutOff, now - TimeSpan.FromDays(7), now);

        Assert.Equal(1, result.Claims);
        Assert.Equal(0, result.Messages);
        Assert.Equal(2, Relays.CountClaims(host.DatabaseFile));
        Assert.Equal(cutOff, Relays.ClaimedAt(host.DatabaseFile, Relays.Ann.Mailbox));
        Assert.Null(Relays.ClaimedAt(host.DatabaseFile, Relays.Bob.Mailbox));
        Assert.Equal(now - TimeSpan.FromDays(3), Relays.ClaimedAt(host.DatabaseFile, Cid.Mailbox));
    }

    [Fact]
    public void PurgeDeletesAnExpiredMessageAndThenItsOldClaim()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock(), Settings(("RetentionDays", "2")));
        Wait.Until(() => host.Store.PurgeCount == 1, "the purge at start");
        DateTimeOffset now = Relays.Start;
        host.Store.Claim(Dan.Mailbox, now - TimeSpan.FromDays(3));
        Add(host, Dan.Mailbox, [9], now - TimeSpan.FromDays(3), null);

        PurgeResult result = host.Store.Purge(now - TimeSpan.FromDays(2), now - TimeSpan.FromDays(7), now);

        Assert.Equal(1, result.Messages);
        Assert.Equal(1, result.Claims);
        Assert.Equal(0, Relays.CountMessages(host.DatabaseFile));
        Assert.Equal(0, Relays.CountClaims(host.DatabaseFile));
    }

    [Fact]
    public void PurgeLogLineCarriesTheNumberOfPrunedClaimsButNoMailboxKey()
    {
        using TempFolder folder = new();
        using LogCapture logs = new();
        using RelayHost host = new(
            folder,
            Relays.Clock(),
            Settings(("RetentionDays", "2")),
            services => services.AddSingleton<ILoggerProvider>(logs));
        Wait.Until(() => host.Store.PurgeCount == 1, "the purge at start");
        host.Store.Claim(Relays.Ann.Mailbox, Relays.Start - TimeSpan.FromDays(3));

        host.Clock.Advance(TimeSpan.FromHours(24));
        Wait.Until(() => host.Store.PurgeCount == 2, "the purge after 24 h");
        Wait.Until(() => PurgeLines(logs).Count == 2, "the log line of the second purge");

        string line = PurgeLines(logs)[1];
        Assert.Equal("Purge removed 0 expired messages, 0 stale nonces and 1 stale claims", line);
        Assert.DoesNotContain(Relays.Ann.Mailbox, line, StringComparison.Ordinal);
        Assert.Equal(0, Relays.CountClaims(host.DatabaseFile));
    }

    [Fact]
    public void ByteCountsMatchTheFileAfterPruning()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock(), Settings(("RetentionDays", "2")));
        Wait.Until(() => host.Store.PurgeCount == 1, "the purge at start");
        DateTimeOffset now = Relays.Start;
        host.Store.Claim(Relays.Ann.Mailbox, now - TimeSpan.FromDays(3));
        host.Store.Claim(Relays.Bob.Mailbox, now - TimeSpan.FromDays(3));
        Add(host, Relays.Bob.Mailbox, new byte[7], now - TimeSpan.FromDays(3), "s1");
        Add(host, Cid.Mailbox, new byte[11], now, "s1");
        host.Store.Claim(Dan.Mailbox, now);
        Add(host, Dan.Mailbox, new byte[13], now, "s2");

        PurgeResult result = host.Store.Purge(now - TimeSpan.FromDays(2), now - TimeSpan.FromDays(7), now);

        Assert.Equal(2, result.Claims);
        using SqliteMailboxStore fresh = new(Options.Create(new RelayOptions { DataFolder = folder.Path }));
        Assert.Equal(fresh.TotalBytes, host.Store.TotalBytes);
        Assert.Equal(fresh.UnclaimedBytes, host.Store.UnclaimedBytes);
        Assert.Equal(fresh.SenderBytes("s1"), host.Store.SenderBytes("s1"));
        Assert.Equal(fresh.SenderBytes("s2"), host.Store.SenderBytes("s2"));
        Assert.Equal(24, host.Store.TotalBytes);
        Assert.Equal(11, host.Store.UnclaimedBytes);
    }

    [Fact]
    public void OnlyTheFirstClaimTakesTheMailboxBytesOutOfTheUnclaimedPool()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        Wait.Until(() => host.Store.PurgeCount == 1, "the purge at start");
        Add(host, Relays.Ann.Mailbox, new byte[5], Relays.Start, null);
        long before = host.Store.UnclaimedBytes;

        host.Store.Claim(Relays.Ann.Mailbox, Relays.Start);
        long afterFirst = host.Store.UnclaimedBytes;
        host.Store.Claim(Relays.Ann.Mailbox, Relays.Start + TimeSpan.FromHours(1));

        Assert.Equal(5, before - afterFirst);
        Assert.Equal(afterFirst, host.Store.UnclaimedBytes);
        Assert.Equal(Relays.Start + TimeSpan.FromHours(1), Relays.ClaimedAt(host.DatabaseFile, Relays.Ann.Mailbox));
    }

    [Fact]
    public async Task PrunedMailboxCountsTowardTheUnclaimedPoolAgain()
    {
        using TempFolder folder = new();
        using RelayHost host = new(
            folder,
            Relays.Clock(),
            Settings(("RetentionDays", "2"), ("UnclaimedMaxBytes", "9")));
        Wait.Until(() => host.Store.PurgeCount == 1, "the purge at start");
        DateTimeOffset now = Relays.Start;
        host.Store.Claim(Relays.Ann.Mailbox, now - TimeSpan.FromDays(3));
        Assert.True(host.Store.IsClaimed(Relays.Ann.Mailbox));

        PurgeResult result = host.Store.Purge(now - TimeSpan.FromDays(2), now - TimeSpan.FromDays(7), now);
        using HttpResponseMessage response = await Relays.PostAsync(host.Client, Relays.Ann.Mailbox, new byte[10]);

        Assert.Equal(1, result.Claims);
        Assert.False(host.Store.IsClaimed(Relays.Ann.Mailbox));
        Assert.Equal(HttpStatusCode.InsufficientStorage, response.StatusCode);
    }

    [Fact]
    public async Task PrunedMailboxFallsUnderTheUnclaimedRetentionUntilItsNextSignedGet()
    {
        using TempFolder folder = new();
        using RelayHost host = new(
            folder,
            Relays.Clock(),
            Settings(("RetentionDays", "10"), ("UnclaimedRetentionDays", "1")));
        Wait.Until(() => host.Store.PurgeCount == 1, "the purge at start");
        DateTimeOffset now = Relays.Start;
        host.Store.Claim(Relays.Ann.Mailbox, now - TimeSpan.FromDays(11));
        PurgeResult pruned = host.Store.Purge(now - TimeSpan.FromDays(10), now - TimeSpan.FromDays(1), now);
        Assert.Equal(1, pruned.Claims);
        await Relays.PostedIdAsync(host.Client, Relays.Ann.Mailbox, [1, 2, 3]);

        host.Clock.Advance(TimeSpan.FromHours(24) + TimeSpan.FromMilliseconds(1));
        Wait.Until(() => host.Store.PurgeCount == 3, "the purge after 24 h");
        Assert.Equal(0, Relays.CountMessages(host.DatabaseFile));
        Assert.Equal(0, Relays.CountClaims(host.DatabaseFile));

        List<(string Id, DateTimeOffset ReceivedAt, byte[] Blob)> listed = await Relays.ListAsync(host, Relays.Ann, 1);

        Assert.Empty(listed);
        Assert.Equal(1, Relays.CountClaims(host.DatabaseFile));
        Assert.Equal(host.Clock.GetUtcNow(), Relays.ClaimedAt(host.DatabaseFile, Relays.Ann.Mailbox));
    }

    [Fact]
    public void StoreOpenedOnAnOlderDatabaseAddsTheClaimTimeIndex()
    {
        using TempFolder folder = new();
        using (SqliteMailboxStore first = new(Options.Create(new RelayOptions { DataFolder = folder.Path })))
        {
            first.Claim(Relays.Ann.Mailbox, Relays.Start);
        }

        string file = Path.Combine(folder.Path, SqliteMailboxStore.FileName);
        Relays.Execute(file, "DROP INDEX claimed_time;");
        Assert.Equal(0, Relays.CountIndexes(file, "claimed_time"));

        using SqliteMailboxStore reopened = new(Options.Create(new RelayOptions { DataFolder = folder.Path }));

        Assert.Equal(1, Relays.CountIndexes(file, "claimed_time"));
        Assert.Equal(Relays.Start, Relays.ClaimedAt(file, Relays.Ann.Mailbox));
    }

    [Fact]
    public void RelayDocsNoLongerSayClaimsAreNeverPruned()
    {
        string docs = Regex.Replace(File.ReadAllText(RelayDocs()), @"\s+", " ");

        Assert.DoesNotContain("claims are never pruned", docs, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("refreshes that time", docs, StringComparison.Ordinal);
        Assert.Contains("bounded only by time and the request rate", docs, StringComparison.Ordinal);
        Assert.Contains("fall under the unclaimed rules", docs, StringComparison.Ordinal);
    }

    private static Dictionary<string, string?> Settings(params (string Name, string Value)[] values)
    {
        Dictionary<string, string?> settings = new(StringComparer.Ordinal);
        foreach ((string name, string value) in values)
        {
            settings["Relay:" + name] = value;
        }

        return settings;
    }

    private static List<string> PurgeLines(LogCapture logs)
    {
        return logs.Lines
            .Where(line => line.Category == typeof(PurgeService).FullName)
            .Select(line => line.Message)
            .Where(message => message.StartsWith("Purge removed", StringComparison.Ordinal))
            .ToList();
    }

    private static void Add(RelayHost host, string mailbox, byte[] blob, DateTimeOffset receivedAt, string? sender)
    {
        Assert.NotNull(host.Store.TryAdd(
            mailbox,
            blob,
            sender,
            receivedAt,
            DateTimeOffset.MinValue,
            int.MaxValue,
            long.MaxValue,
            long.MaxValue,
            long.MaxValue,
            long.MaxValue,
            out _));
    }

    private static string RelayDocs()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Verdict.slnx")))
        {
            folder = folder.Parent;
        }

        Assert.NotNull(folder);
        return Path.Combine(folder.FullName, "docs", "relay.md");
    }
}
