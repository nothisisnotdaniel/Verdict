using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using Verdict.Core.Identity;
using Verdict.Core.Relay;
using Verdict.Identity;
using Verdict.Native;

namespace Verdict.Core.Tests.Identity;

/// <summary>AC-10: settings.json, requests.json and outbox.json are written owner-only (0600) and refused, with a
/// fixed message and the file left as it was, when they are a link, not a regular file, owned by another user,
/// open to group or others, or of the wrong shape or version.</summary>
public sealed class DesktopStoreTests : IDisposable
{
    private const UnixFileMode OwnerReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private static readonly Regex Version = new("\"version\":\\s*[1-7]", RegexOptions.None, TimeSpan.FromSeconds(1));

    private readonly TempFolder temp = new();

    public static TheoryData<string> Stores => new() { SettingsStore.FileName, RequestStore.FileName, FileOutboxStore.FileName };

    public void Dispose()
    {
        temp.Dispose();
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public void Write_ThenLoad_SameContent(string file)
    {
        Write(file);

        Load(file, null);

        switch (file)
        {
            case SettingsStore.FileName:
                VerdictSettings settings = new SettingsStore(temp.Path).Load();
                Assert.Equal(("Alice", "https://relay.example/"), (settings.Name, settings.RelayUrl));
                break;
            case RequestStore.FileName:
                StoredRequest stored = Assert.Single(new RequestStore(temp.Path).Load());
                Assert.Equal("request-1", stored.Record.Id);
                Assert.Equal(4, stored.Revision);
                Assert.Equal("c1", Assert.Single(stored.CommentIds).CommentId);
                break;
            default:
                OutboxItem item = Assert.Single(new FileOutboxStore(temp.Path).Items);
                Assert.Equal("item-1", item.Id);
                Assert.Equal(OutboxState.NotYetDelivered, item.State);
                Assert.Equal([1, 2, 3], item.Blob);
                break;
        }
    }

    // Job 725: a save with a byte limit below the file cap refuses a larger file before writing anything (no
    // temporary file); a file of exactly the limit is saved.
    [Fact]
    public void RequestSave_OverLimit_ThrowsFileUnchanged()
    {
        Write(RequestStore.FileName);
        string path = Path.Combine(temp.Path, RequestStore.FileName);
        byte[] before = File.ReadAllBytes(path);
        RequestStore store = new(temp.Path);
        IReadOnlyList<StoredRequest> loaded = store.Load();

        Assert.Throws<RequestFileFullException>(() => store.Save([.. loaded, .. loaded], before.Length));

        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.False(File.Exists(path + ".new"));
        store.Save(loaded, before.Length);
        Assert.Equal(before, File.ReadAllBytes(path));
        store.Save(loaded, long.MaxValue);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    // Job 738 AC-1: the measure of an entry is exactly the bytes Save writes for it: the file of two entries is the
    // fixed wrapper, the two measured entries and one comma, and each entry's bytes sit where the measure says.
    [Fact]
    public void EntryBytes_EqualsSavedEntryBytes()
    {
        Write(RequestStore.FileName);
        string path = Path.Combine(temp.Path, RequestStore.FileName);
        RequestStore store = new(temp.Path);
        StoredRequest first = Assert.Single(store.Load());
        StoredRequest second = new()
        {
            Record = first.Record,
            At = first.At,
            Revision = 12345,
            CommentIds = [],
            Answered = [Requests.Ann],
            OwnVerdict = "o1 \u00fc \"quoted\" <tag>",
            Deliveries = [],
            Reminded = Requests.Start,
            Reopened = null,
        };

        store.Save([first, second]);

        byte[] written = File.ReadAllBytes(path);
        byte[] prefix = Encoding.UTF8.GetBytes("{\"version\":" + RequestStore.Version + ",\"requests\":[");
        byte[] suffix = Encoding.UTF8.GetBytes("]}");
        long firstBytes = RequestStore.EntryBytes(first);
        long secondBytes = RequestStore.EntryBytes(second);
        Assert.NotEqual(firstBytes, secondBytes);
        Assert.Equal(prefix.Length + firstBytes + 1 + secondBytes + suffix.Length, written.Length);
        Assert.Equal(prefix, written[..prefix.Length]);
        Assert.Equal((byte)'{', written[prefix.Length]);
        Assert.Equal((byte)'}', written[prefix.Length + (int)firstBytes - 1]);
        Assert.Equal((byte)',', written[prefix.Length + (int)firstBytes]);
        Assert.Equal((byte)'{', written[prefix.Length + (int)firstBytes + 1]);
        Assert.Equal(suffix, written[^suffix.Length..]);
    }

    // Job 996 AC-11: version 7 writes droppedComments on every entry (empty when there are none) and reads it back in
    // order; a dropped entry of another shape is refused with the file error and the file left as it is.
    [Fact]
    public void RequestStore_Version7_DroppedComments()
    {
        Write(RequestStore.FileName);
        string path = Path.Combine(temp.Path, RequestStore.FileName);
        RequestStore store = new(temp.Path);
        StoredRequest first = Assert.Single(store.Load());
        Assert.Empty(first.DroppedComments);
        Assert.Contains("\"version\":7,", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Contains("\"reopened\":null,\"droppedComments\":[]}", File.ReadAllText(path), StringComparison.Ordinal);
        StoredRequest dropped = new()
        {
            Record = first.Record,
            At = first.At,
            Revision = first.Revision,
            CommentIds = [],
            Answered = first.Answered,
            OwnVerdict = first.OwnVerdict,
            Deliveries = first.Deliveries,
            Reminded = first.Reminded,
            Reopened = first.Reopened,
            DroppedComments =
            [
                new DroppedComment("c2", Requests.Start.AddMinutes(1)),
                new DroppedComment("c1", Requests.Start.AddMinutes(2)),
            ],
        };

        store.Save([dropped]);

        StoredRequest loaded = Assert.Single(new RequestStore(temp.Path).Load());
        Assert.Equal(
            [("c2", Requests.Start.AddMinutes(1)), ("c1", Requests.Start.AddMinutes(2))],
            loaded.DroppedComments.Select(item => (item.CommentId, item.At)));
        string good = File.ReadAllText(path);
        Assert.Contains("\"droppedComments\":[{\"commentId\":\"c2\",\"at\":", good, StringComparison.Ordinal);
        foreach (string bad in new[]
        {
            good.Replace("\"droppedComments\":[", "\"droppedComments\":[{},", StringComparison.Ordinal),
            good.Replace("{\"commentId\":\"c2\",", "{\"commentId\":\"c2\",\"extra\":1,", StringComparison.Ordinal),
            good.Replace("{\"commentId\":\"c2\",", "{\"commentId\":\"bad id\",", StringComparison.Ordinal),
            good.Replace("\"droppedComments\":[", "\"droppedComments\":null,\"x\":[", StringComparison.Ordinal),
        })
        {
            Assert.NotEqual(good, bad);
            File.WriteAllText(path, bad);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, OwnerReadWrite);
            }

            IdentityException error = Assert.Throws<IdentityException>(() => new RequestStore(temp.Path).Load());

            Assert.Equal("The request file is not valid.", error.Message);
            Assert.Equal(bad, File.ReadAllText(path));
        }
    }

    [UnixTheory]
    [MemberData(nameof(Stores))]
    [UnsupportedOSPlatform("windows")]
    public void Write_OwnerOnly(string file)
    {
        Write(file);

        Assert.Equal(OwnerReadWrite, File.GetUnixFileMode(Path.Combine(temp.Path, file)));
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public void Missing_IsEmpty(string file)
    {
        Load(file, null);

        Assert.Empty(Directory.GetFiles(temp.Path));
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public void BadShapeOrVersion_RefusedLeftUnchanged(string file)
    {
        Write(file);
        string path = Path.Combine(temp.Path, file);
        string good = File.ReadAllText(path);
        foreach (string bad in new[]
        {
            Version.Replace(good, file == RequestStore.FileName ? "\"version\":8" : "\"version\":5", 1),
            Version.Replace(good, "$0,\"extra\":true", 1),
            Version.Replace(good, "\"version\":\"1\"", 1),
            "[]",
            "{",
        })
        {
            File.WriteAllText(path, bad);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, OwnerReadWrite);
            }

            IdentityException error = Assert.Throws<IdentityException>(() => Load(file, null));

            Assert.Equal(What(file) + " is not valid.", error.Message);
            Assert.Equal(bad, File.ReadAllText(path));
        }
    }

    [UnixTheory]
    [MemberData(nameof(Stores))]
    [UnsupportedOSPlatform("windows")]
    public void Link_Refused(string file)
    {
        string target = Path.Combine(temp.Path, "target.json");
        File.WriteAllText(target, "{}");
        File.SetUnixFileMode(target, OwnerReadWrite);
        File.CreateSymbolicLink(Path.Combine(temp.Path, file), target);

        IdentityException error = Assert.Throws<IdentityException>(() => Load(file, null));

        Assert.Equal(What(file) + " is a link.", error.Message);
        Assert.Equal("{}", File.ReadAllText(target));
    }

    [UnixTheory]
    [MemberData(nameof(Stores))]
    [UnsupportedOSPlatform("windows")]
    public void Fifo_Refused(string file)
    {
        SpecialFiles.MakeFifo(Path.Combine(temp.Path, file));

        IdentityException error = Assert.Throws<IdentityException>(() => Load(file, null));

        Assert.Equal(What(file) + " is not a regular file.", error.Message);
    }

    [UnixTheory]
    [MemberData(nameof(Stores))]
    [UnsupportedOSPlatform("windows")]
    public void WideMode_RefusedLeftUnchanged(string file)
    {
        Write(file);
        string path = Path.Combine(temp.Path, file);
        File.SetUnixFileMode(path, OwnerReadWrite | UnixFileMode.GroupRead);
        byte[] before = File.ReadAllBytes(path);

        IdentityException error = Assert.Throws<IdentityException>(() => Load(file, null));

        Assert.Equal(What(file) + " grants access to group or others.", error.Message);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(OwnerReadWrite | UnixFileMode.GroupRead, File.GetUnixFileMode(path));
    }

    [UnixTheory]
    [MemberData(nameof(Stores))]
    [UnsupportedOSPlatform("windows")]
    public void OtherOwner_Refused(string file)
    {
        Write(file);

        // The test cannot chown the file away, so it asks for another owner instead; the folder check comes first.
        IdentityException error = Assert.Throws<IdentityException>(
            () => Load(file, NativeFile.EffectiveUser()!.Value + 1));

        Assert.Equal("The data folder is owned by another user.", error.Message);
    }

    private static string What(string file)
    {
        return file switch
        {
            SettingsStore.FileName => "The settings file",
            RequestStore.FileName => "The request file",
            _ => "The outbox file",
        };
    }

    private void Write(string file)
    {
        FakeTimeProvider clock = new(Requests.Start);
        switch (file)
        {
            case SettingsStore.FileName:
                new SettingsStore(temp.Path).Save(new VerdictSettings("Alice", "https://relay.example/"));
                break;
            case RequestStore.FileName:
                DecisionRequest request = Requests.Open(clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve]);
                request.AddComment(Requests.Eve, "Fine.");
                new RequestStore(temp.Path).Save(
                [
                    new StoredRequest
                    {
                        Record = request.ToRecord(),
                        At = Requests.Start,
                        Revision = 4,
                        CommentIds = [new CommentKey(Requests.Eve, "c1")],
                        Answered = [],
                        OwnVerdict = null,
                        Deliveries = [new Delivery(Requests.Ann, "item-1")],
                        Reminded = null,
                        Reopened = null,
                    },
                ]);
                break;
            default:
                new FileOutboxStore(temp.Path).Add(new OutboxItem("item-1", Instances.Bytes(1), [1, 2, 3], Requests.Start));
                break;
        }

        Assert.Equal('{', Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(temp.Path, file)))[0]);
    }

    private void Load(string file, uint? owner)
    {
        uint? who = owner ?? NativeFile.EffectiveUser();
        switch (file)
        {
            case SettingsStore.FileName:
                new SettingsStore(temp.Path, who, NativePlatform.Current).Load();
                break;
            case RequestStore.FileName:
                new RequestStore(temp.Path, who, NativePlatform.Current).Load();
                break;
            default:
                _ = new FileOutboxStore(temp.Path, who, NativePlatform.Current);
                break;
        }
    }
}
