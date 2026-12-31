using System.Runtime.Versioning;
using System.Text;
using Verdict.Core.Identity;
using Verdict.Core.Relay;
using Verdict.Identity;
using Verdict.Native;

namespace Verdict.Core.Tests.Identity;

/// <summary>Job 1159: the files two programs on one data folder share besides their data: <c>commit.json</c>
/// (<see cref="RequestCommit"/>), <c>invites.json</c> (<see cref="InviteMarkers"/>), <c>relay.lock</c> and
/// <c>intake.lock</c> (<see cref="FolderLock"/>).</summary>
public sealed class SharedFolderFilesTests : IDisposable
{
    private const UnixFileMode OwnerReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private static readonly DateTimeOffset Now = Requests.Start;

    private readonly TempFolder temp = new();

    public static TheoryData<string> Files => new() { RequestCommit.FileName, InviteMarkers.FileName };

    public static TheoryData<string> Locks => new() { FolderLock.Relay, FolderLock.Intake };

    public static TheoryData<int, bool> Steps => new()
    {
        { (int)CommitStep.JournalWritten, false },
        { (int)CommitStep.RequestsSaved, true },
        { (int)CommitStep.OutboxSaved, true },
    };

    public void Dispose()
    {
        temp.Dispose();
    }

    // AC-13: after a stop at any step the next holder ends with both the requests and the item, or with neither.
    [Theory]
    [MemberData(nameof(Steps))]
    public void ACommitThatStoppedIsFinishedOrDropped(int step, bool saved)
    {
        Folder first = new(temp.Path);
        using (PeerStore.PeerLock held = first.Take())
        {
            first.Commit.Save(held, [Stored("Before?")], [Item("item-0")], null);
            first.Commit.AfterStep = reached =>
            {
                if (reached == (CommitStep)step)
                {
                    throw new StoppedException();
                }
            };
            Assert.Throws<StoppedException>(
                () => first.Commit.Save(held, [Stored("Before?"), Stored("After?")], [Item("item-1")], null));
        }

        Folder next = new(temp.Path);
        Assert.True(next.Commit.Pending);
        using (PeerStore.PeerLock held = next.Take())
        {
            next.Commit.Finish(held);
            next.Commit.Finish(held);
        }

        Assert.False(next.Commit.Pending);
        Assert.Equal(saved ? 2 : 1, new RequestStore(temp.Path).Load().Count);
        string[] items = saved ? ["item-0", "item-1"] : ["item-0"];
        Assert.Equal(items, new FileOutboxStore(temp.Path).Items.Select(item => item.Id));
    }

    // AC-13: a refused write of the requests leaves nothing of the change, and no commit file.
    [Fact]
    public void ARefusedWriteLeavesNothingOfTheChange()
    {
        Folder folder = new(temp.Path);
        using PeerStore.PeerLock held = folder.Take();
        folder.Commit.Save(held, [Stored("Before?")], [Item("item-0")], null);
        byte[] before = File.ReadAllBytes(PathOf(RequestStore.FileName));
        folder.Requests.BeforeWrite = name =>
        {
            if (name == RequestStore.FileName)
            {
                throw new IOException("The disk refuses the write.");
            }
        };

        Assert.Throws<IOException>(
            () => folder.Commit.Save(held, [Stored("After?")], [Item("item-1")], null));

        Assert.False(folder.Commit.Pending);
        Assert.Equal(before, File.ReadAllBytes(PathOf(RequestStore.FileName)));
        Assert.Equal("item-0", Assert.Single(new FileOutboxStore(temp.Path).Items).Id);
    }

    // AC-14: an invite of another program counts until it expires or is taken off, the own ones never do.
    [Fact]
    public void InvitesOfOthersCountUntilTheyExpireOrAreTakenOff()
    {
        Folder folder = new(temp.Path);
        InviteMarkers markers = new(temp.Path);
        using PeerStore.PeerLock held = folder.Take();
        Assert.False(markers.AnyOther([], Now));

        string own = markers.Add(held, Now.AddMinutes(10), Now);
        string other = new InviteMarkers(temp.Path).Add(held, Now.AddMinutes(20), Now);

        Assert.True(markers.AnyOther([own], Now));
        Assert.False(markers.AnyOther([own, other], Now));
        Assert.False(markers.AnyOther([own], Now.AddMinutes(20)));
        markers.Remove(held, [other]);
        Assert.False(markers.AnyOther([own], Now));
        Assert.True(markers.AnyOther([], Now));
        markers.Add(held, Now.AddMinutes(90), Now.AddMinutes(60));
        Assert.DoesNotContain(own, File.ReadAllText(PathOf(InviteMarkers.FileName)), StringComparison.Ordinal);
    }

    // AC-12, AC-13: one holder at a time; a lock file that is left over blocks nothing.
    [Theory]
    [MemberData(nameof(Locks))]
    public void OneHolderAtATime_ALeftoverFileBlocksNothing(string name)
    {
        using (FolderLock? first = FolderLock.TryTake(temp.Path, name))
        {
            Assert.NotNull(first);
            Assert.Null(FolderLock.TryTake(temp.Path, name));
        }

        Assert.True(File.Exists(PathOf(name)));
        using FolderLock? next = FolderLock.TryTake(temp.Path, name);
        Assert.NotNull(next);
    }

    [Fact]
    public void AnUnknownLockNameIsRefused()
    {
        Assert.Throws<ArgumentException>(() => FolderLock.TryTake(temp.Path, "other.lock"));
        Assert.Empty(Directory.GetFiles(temp.Path));
    }

    // AC-16
    [UnixTheory]
    [MemberData(nameof(Files))]
    [UnsupportedOSPlatform("windows")]
    public void FilesAreOwnerOnly(string name)
    {
        Write(name);

        Assert.Equal(OwnerReadWrite, File.GetUnixFileMode(PathOf(name)));
    }

    // AC-16
    [Theory]
    [MemberData(nameof(Files))]
    public void InvalidContentIsRefusedLeftUnchanged(string name)
    {
        Write(name);
        string good = File.ReadAllText(PathOf(name));
        foreach (string bad in new[]
        {
            good.Replace("\"version\":1", "\"version\":2", StringComparison.Ordinal),
            good.Replace("\"version\":1", "\"version\":1,\"extra\":\"peer text\"", StringComparison.Ordinal),
            "{\"version\":1}",
            "[]",
            "{",
        })
        {
            Assert.NotEqual(good, bad);
            Put(name, Encoding.UTF8.GetBytes(bad));

            IdentityException error = Assert.Throws<IdentityException>(() => Read(name, null));

            Assert.Equal(What(name) + " is not valid.", error.Message);
            Assert.Equal(bad, File.ReadAllText(PathOf(name)));
        }
    }

    // AC-16: a commit file with a hash that is not one.
    [Fact]
    public void ACommitWithABadHashIsRefused()
    {
        Put(
            RequestCommit.FileName,
            Encoding.UTF8.GetBytes(
                "{\"version\":1,\"requests\":\"" + new string('z', 64) + "\",\"items\":[]}"));

        IdentityException error = Assert.Throws<IdentityException>(() => Read(RequestCommit.FileName, null));

        Assert.Equal("The commit file is not valid.", error.Message);
    }

    // AC-16
    [UnixTheory]
    [MemberData(nameof(Files))]
    [UnsupportedOSPlatform("windows")]
    public void ALinkIsRefused(string name)
    {
        string target = PathOf("target.json");
        Put("target.json", Encoding.UTF8.GetBytes("{}"));
        File.CreateSymbolicLink(PathOf(name), target);

        IdentityException error = Assert.Throws<IdentityException>(() => Read(name, null));

        Assert.Equal(What(name) + " is a link.", error.Message);
        Assert.Equal("{}", File.ReadAllText(target));
    }

    // AC-16
    [UnixTheory]
    [MemberData(nameof(Files))]
    [UnsupportedOSPlatform("windows")]
    public void ANonRegularFileIsRefused(string name)
    {
        SpecialFiles.MakeFifo(PathOf(name));

        IdentityException error = Assert.Throws<IdentityException>(() => Read(name, null));

        Assert.Equal(What(name) + " is not a regular file.", error.Message);
    }

    // AC-16
    [UnixTheory]
    [MemberData(nameof(Files))]
    [UnsupportedOSPlatform("windows")]
    public void WiderAccessIsRefused(string name)
    {
        Write(name);
        File.SetUnixFileMode(PathOf(name), OwnerReadWrite | UnixFileMode.GroupRead);

        IdentityException error = Assert.Throws<IdentityException>(() => Read(name, null));

        Assert.Equal(What(name) + " grants access to group or others.", error.Message);
    }

    // AC-16: the test cannot chown the file away, so it asks for another owner instead; the folder comes first.
    [UnixTheory]
    [MemberData(nameof(Files))]
    [UnsupportedOSPlatform("windows")]
    public void AnotherOwnerIsRefused(string name)
    {
        Write(name);

        IdentityException error = Assert.Throws<IdentityException>(
            () => Read(name, NativeFile.EffectiveUser()!.Value + 1));

        Assert.Equal("The data folder is owned by another user.", error.Message);
    }

    // AC-16: the locks are refused as identity.lock is.
    [UnixTheory]
    [MemberData(nameof(Locks))]
    [UnsupportedOSPlatform("windows")]
    public void LocksAreOwnerOnlyAndRefusedOtherwise(string name)
    {
        FolderLock.TryTake(temp.Path, name)!.Dispose();
        Assert.Equal(OwnerReadWrite, File.GetUnixFileMode(PathOf(name)));
        uint other = NativeFile.EffectiveUser()!.Value + 1;
        Assert.Equal(
            "The data folder is owned by another user.",
            Assert.Throws<IdentityException>(
                () => FolderLock.TryTake(temp.Path, name, other, NativePlatform.Current)).Message);

        File.SetUnixFileMode(PathOf(name), OwnerReadWrite | UnixFileMode.OtherRead);
        AssertLockRefused(name, "The lock file grants access to group or others.");
        File.Delete(PathOf(name));
        Put("target", [1]);
        File.CreateSymbolicLink(PathOf(name), PathOf("target"));
        AssertLockRefused(name, "The lock file is a link.");
        File.Delete(PathOf(name));
        SpecialFiles.MakeFifo(PathOf(name));
        AssertLockRefused(name, "The lock file is not a regular file.");
    }

    private void AssertLockRefused(string name, string text)
    {
        IdentityException error = Assert.Throws<IdentityException>(() => FolderLock.TryTake(temp.Path, name));
        Assert.Equal(text, error.Message);
    }

    private static string What(string name)
    {
        return name == RequestCommit.FileName ? "The commit file" : "The invite file";
    }

    private static OutboxItem Item(string id)
    {
        return new OutboxItem(id, Instances.Bytes(1), [1, 2, 3], Now);
    }

    private static StoredRequest Stored(string comment)
    {
        DecisionRequest request = Requests.Open(
            new FakeTimeProvider(Now), DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve]);
        request.AddComment(Requests.Eve, comment);
        return new StoredRequest
        {
            Record = request.ToRecord(),
            At = Now,
            Revision = 1,
            CommentIds = [new CommentKey(Requests.Eve, "c1")],
            Answered = [],
            OwnVerdict = null,
            Deliveries = [],
            Reminded = null,
            Reopened = null,
        };
    }

    private string PathOf(string name)
    {
        return Path.Combine(temp.Path, name);
    }

    private void Put(string name, byte[] bytes)
    {
        File.WriteAllBytes(PathOf(name), bytes);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(PathOf(name), OwnerReadWrite);
        }
    }

    /// <summary>Lets the store write <paramref name="name"/>; a commit file stays only when the commit stops.
    /// </summary>
    private void Write(string name)
    {
        Folder folder = new(temp.Path);
        using PeerStore.PeerLock held = folder.Take();
        if (name == InviteMarkers.FileName)
        {
            new InviteMarkers(temp.Path).Add(held, Now.AddMinutes(10), Now);
            return;
        }

        folder.Commit.AfterStep = _ => throw new StoppedException();
        Assert.Throws<StoppedException>(() => folder.Commit.Save(held, [Stored("Fine.")], [Item("item-1")], null));
    }

    private void Read(string name, uint? owner)
    {
        uint? who = owner ?? NativeFile.EffectiveUser();
        if (name == InviteMarkers.FileName)
        {
            new InviteMarkers(temp.Path, who, NativePlatform.Current).AnyOther([], Now);
            return;
        }

        Folder folder = new(temp.Path);
        using PeerStore.PeerLock held = folder.Take();
        new RequestCommit(temp.Path, folder.Requests, folder.Outbox, who, NativePlatform.Current).Finish(held);
    }

    /// <summary>The stores of one program on the folder.</summary>
    private sealed class Folder
    {
        private readonly PeerStore peers;

        public Folder(string path)
        {
            peers = new PeerStore(path);
            Requests = new RequestStore(path);
            Outbox = new FileOutboxStore(path);
            Commit = new RequestCommit(path, Requests, Outbox);
        }

        public RequestStore Requests { get; }

        public FileOutboxStore Outbox { get; }

        public RequestCommit Commit { get; }

        public PeerStore.PeerLock Take()
        {
            return peers.LockForChange(TimeSpan.Zero);
        }
    }

    private sealed class StoppedException : Exception;
}
