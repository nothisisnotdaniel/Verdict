using System.Runtime.Versioning;
using System.Text;
using Verdict.Core.Identity;
using Verdict.Identity;
using Verdict.Native;
using Verdict.Tests.Shared;

namespace Verdict.Core.Tests.Identity;

/// <summary>Job 1168 AC-3, AC-8, AC-10, AC-14: what the folder check says for each state of a data folder, that it
/// changes nothing, and that a <see cref="PeerStore"/> that does not convert refuses by the same rule.</summary>
public sealed class FolderCheckTests : IDisposable
{
    private const string KeyMissing = "A key file is missing.";
    private const string InvalidRequests = "The request file is not valid.";

    private static readonly PublicIdentity Own = new("own", Instances.Bytes(1), Instances.Bytes(2));

    /// <summary>Every state by name: how to make it, the result, and the text of the refusal (null: none).</summary>
    private static readonly Dictionary<string, (Action<string> Make, FolderState State, string? Refusal)> Cases = new()
    {
        ["empty folder"] = (_ => { }, FolderState.NewFolder, null),
        ["other files only"] = (
            folder => ContactsFolder.Put(folder, "settings.json", [1]), FolderState.NewFolder, null),
        ["draft naming nobody, no keys"] = (
            folder => ContactsFolder.PutRequest(folder, ContactsFolder.DraftNamingNobody()),
            FolderState.NewFolder, null),
        ["format 1"] = (Contacts(1, keys: true), FolderState.NeedsUpdate, PeerStore.NeedsUpdate),
        ["format 2"] = (Contacts(2, keys: true), FolderState.NeedsUpdate, PeerStore.NeedsUpdate),
        ["format 1, no keys"] = (Contacts(1, keys: false), FolderState.NeedsUpdate, PeerStore.NeedsUpdate),
        ["format 2, no keys"] = (Contacts(2, keys: false), FolderState.NeedsUpdate, PeerStore.NeedsUpdate),
        ["format 3"] = (Contacts(3, keys: true), FolderState.Ready, null),
        ["format 3, empty"] = (Files(PeerStore.FileName, 3, keys: true), FolderState.Ready, null),
        ["format 3, empty, no keys"] = (Files(PeerStore.FileName, 3, keys: false), FolderState.NewFolder, null),
        ["format 3, empty, one key"] = (
            folder =>
            {
                ContactsFolder.Put(folder, PeerStore.FileName, ContactsFolder.Empty(3));
                ContactsFolder.Put(folder, KeyStore.SigningFile, Instances.Bytes(61));
            },
            FolderState.NewFolder, null),
        ["format 3, contacts, no keys"] = (Contacts(3, keys: false), FolderState.Unreadable, KeyMissing),
        ["format 3, removed name, no keys"] = (
            folder => ContactsFolder.Put(folder, PeerStore.FileName, Encoding.UTF8.GetBytes(
                "{\"version\":3,\"peers\":[],\"removed\":[{\"id\":\""
                + ParticipantId.FromSigningKey(Instances.Bytes(51)).Value + "\",\"name\":\"Cleo\"}]}")),
            FolderState.Unreadable, KeyMissing),
        ["format 3, empty, a copy, no keys"] = (
            folder =>
            {
                ContactsFolder.Put(folder, PeerStore.FileName, ContactsFolder.Empty(3));
                ContactsFolder.Put(folder, PeerStore.Version2FileName, ContactsFolder.Empty(2));
            },
            FolderState.Unreadable, KeyMissing),
        ["format 3, empty, damaged requests, no keys"] = (
            folder =>
            {
                ContactsFolder.Put(folder, PeerStore.FileName, ContactsFolder.Empty(3));
                ContactsFolder.Put(folder, RequestStore.FileName, [1]);
            },
            FolderState.Unreadable, InvalidRequests),
        ["format 3, damaged requests, keys"] = (
            folder =>
            {
                Contacts(3, keys: true)(folder);
                ContactsFolder.Put(folder, RequestStore.FileName, [1]);
            },
            FolderState.Ready, null),
        ["format 4"] = (Files(PeerStore.FileName, 4, keys: true), FolderState.Unreadable, PeerStore.Invalid),
        ["format 4, no keys"] = (
            Files(PeerStore.FileName, 4, keys: false), FolderState.Unreadable, PeerStore.Invalid),
        ["format 0"] = (Files(PeerStore.FileName, 0, keys: true), FolderState.Unreadable, PeerStore.Invalid),
        ["damaged"] = (
            folder => ContactsFolder.Put(folder, PeerStore.FileName, "{\"version\":3"u8.ToArray()),
            FolderState.Unreadable, PeerStore.Invalid),
        ["a folder in place of peers.json"] = (
            folder => Directory.CreateDirectory(Path.Combine(folder, PeerStore.FileName)),
            FolderState.Unreadable, "The peer file is not a regular file."),
        ["keys only"] = (ContactsFolder.PutKeys, FolderState.NeedsUpdate, PeerStore.NeedsUpdate),
        ["one key only"] = (
            folder => ContactsFolder.Put(folder, KeyStore.SealingFile, Instances.Bytes(62)),
            FolderState.NeedsUpdate, PeerStore.NeedsUpdate),
        ["keys, draft naming nobody"] = (
            folder =>
            {
                ContactsFolder.PutKeys(folder);
                ContactsFolder.PutRequest(folder, ContactsFolder.DraftNamingNobody());
            },
            FolderState.NeedsUpdate, PeerStore.NeedsUpdate),
        ["keys, damaged requests"] = (
            folder =>
            {
                ContactsFolder.PutKeys(folder);
                ContactsFolder.Put(folder, RequestStore.FileName, [1]);
            },
            FolderState.Unreadable, InvalidRequests),
        ["copy of format 1"] = (
            Files(PeerStore.Version1FileName, 1, keys: true),
            FolderState.ContactsMissing, PeerStore.ContactsMissing),
        ["copy of format 2"] = (
            Files(PeerStore.Version2FileName, 2, keys: true),
            FolderState.ContactsMissing, PeerStore.ContactsMissing),
        ["copy of format 2, no keys"] = (
            Files(PeerStore.Version2FileName, 2, keys: false),
            FolderState.ContactsMissing, PeerStore.ContactsMissing),
        ["draft with a decider"] = (
            WithRequest(() => ContactsFolder.DraftNaming(decider: true, consulted: false)),
            FolderState.ContactsMissing, PeerStore.ContactsMissing),
        ["draft with a consulted person"] = (
            WithRequest(() => ContactsFolder.DraftNaming(decider: false, consulted: true)),
            FolderState.ContactsMissing, PeerStore.ContactsMissing),
        ["open request"] = (
            WithRequest(ContactsFolder.OpenRequest), FolderState.ContactsMissing, PeerStore.ContactsMissing),
    };

    private readonly TempFolder temp = new();

    public static TheoryData<string> Names => new(Cases.Keys);

    public void Dispose()
    {
        temp.Dispose();
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void TheCheckSaysWhatTheFolderIsAndChangesNothing(string name)
    {
        (Action<string> make, FolderState state, string? refusal) = Cases[name];
        make(temp.Path);
        string[] before = FolderSnapshot.Of(temp.Path);

        Assert.Equal(state, FolderCheck.Look(temp.Path));
        Assert.Equal(refusal, new PeerStore(temp.Path).Refusal());

        Assert.Equal(before, FolderSnapshot.Of(temp.Path));
    }

    // AC-3, AC-10, AC-14: a store that does not convert refuses every call in a folder the check does not call new or
    // ready, and leaves it as it is.
    [Theory]
    [MemberData(nameof(Names))]
    public void AStoreThatDoesNotConvertRefusesByTheSameRule(string name)
    {
        (Action<string> make, _, string? refusal) = Cases[name];
        make(temp.Path);
        string[] before = FolderSnapshot.Of(temp.Path);
        PeerStore store = new(temp.Path);
        if (refusal is null)
        {
            _ = store.Load(Own);
            return;
        }

        Action[] calls =
        [
            () => store.CheckBeforeOpen(),
            () => store.Load(Own),
            () => store.LoadIfChanged(Own),
            () => store.Change(Own, _ => Assert.Fail("The change must not run.")),
            () => store.Save(new PeerBook(Own)),
            () => store.LockForChange(TimeSpan.Zero).Dispose(),
        ];
        Assert.All(calls, call => Assert.Equal(refusal, Assert.Throws<IdentityException>(call).Message));

        Assert.Equal(before, FolderSnapshot.Of(temp.Path));
    }

    [Fact]
    public void AMissingFolderIsNewAndStaysMissing()
    {
        string missing = Path.Combine(temp.Path, "missing");

        Assert.Equal(FolderState.NewFolder, FolderCheck.Look(missing));

        Assert.False(Directory.Exists(missing));
    }

    [Fact]
    public void AFileInPlaceOfTheFolderCannotBeRead()
    {
        string file = Path.Combine(temp.Path, "file");
        File.WriteAllText(file, "x");

        Assert.Equal(FolderState.Unreadable, FolderCheck.Look(file));

        Assert.Equal("x", File.ReadAllText(file));
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void ALinkToAFolderAndALinkedContactsFileCannotBeRead()
    {
        string real = Directory.CreateDirectory(Path.Combine(temp.Path, "real")).FullName;
        Contacts(3, keys: true)(real);
        string link = Path.Combine(temp.Path, "link");
        Directory.CreateSymbolicLink(link, real);
        string linked = Directory.CreateDirectory(Path.Combine(temp.Path, "linked")).FullName;
        ContactsFolder.PutKeys(linked);
        File.CreateSymbolicLink(
            Path.Combine(linked, PeerStore.FileName), Path.Combine(real, PeerStore.FileName));

        Assert.Equal(FolderState.Ready, FolderCheck.Look(real));
        Assert.Equal(FolderState.Unreadable, FolderCheck.Look(link));
        Assert.Equal(FolderState.Unreadable, FolderCheck.Look(linked));
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void AContactsFileThatOthersMayReadCannotBeReadAndKeepsItsMode()
    {
        Contacts(3, keys: true)(temp.Path);
        string path = Path.Combine(temp.Path, PeerStore.FileName);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        string[] before = FolderSnapshot.Of(temp.Path);

        Assert.Equal(FolderState.Unreadable, FolderCheck.Look(temp.Path));

        Assert.Equal(before, FolderSnapshot.Of(temp.Path));
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void AFolderOfAnotherUserCannotBeRead()
    {
        Contacts(3, keys: true)(temp.Path);

        FolderFinding found = FolderCheck.Find(
            temp.Path, NativeFile.EffectiveUser()!.Value + 1, NativePlatform.Current);

        Assert.Equal(FolderState.Unreadable, found.State);
        Assert.Null(found.HasContactsFile);
    }

    // AC-8, AC-10: a folder that others may read is not narrowed by the check or by a refusal.
    [UnixTheory]
    [UnsupportedOSPlatform("windows")]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public void AFolderOthersMayReadKeepsItsMode(int version)
    {
        const UnixFileMode Shared = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        Files(PeerStore.FileName, version, keys: true)(temp.Path);
        File.SetUnixFileMode(temp.Path, Shared);

        Assert.NotEqual(FolderState.Ready, FolderCheck.Look(temp.Path));
        Assert.Throws<IdentityException>(() => new PeerStore(temp.Path).Load(Own));

        Assert.Equal(Shared, File.GetUnixFileMode(temp.Path));
    }

    [Fact]
    public void TheCheckAnswersWhileAnotherProgramHoldsTheIdentityLock()
    {
        Contacts(3, keys: true)(temp.Path);
        using IdentityLock held = IdentityLock.Acquire(
            temp.Path, NativeFile.EffectiveUser(), NativePlatform.Current, TimeSpan.Zero, null);

        Assert.Equal(FolderState.Ready, FolderCheck.Look(temp.Path));
    }

    // AC-10: a file gone since the store saw it keeps its own text, and no new file is written.
    [Fact]
    public void AFileGoneSinceTheStoreSawItIsRefusedAsGone()
    {
        Contacts(3, keys: true)(temp.Path);
        PeerStore store = new(temp.Path);
        PeerBook book = store.Load(Own);
        File.Delete(Path.Combine(temp.Path, PeerStore.FileName));
        string[] before = FolderSnapshot.Of(temp.Path);

        Action[] calls =
        [
            () => store.Load(Own),
            () => store.LoadIfChanged(Own),
            () => store.Change(Own, _ => { }),
            () => store.Save(book),
        ];
        Assert.All(calls, call => Assert.Equal(PeerStore.Gone, Assert.Throws<IdentityException>(call).Message));

        Assert.Equal(before, FolderSnapshot.Of(temp.Path));
    }

    private static Action<string> Contacts(int version, bool keys)
    {
        return folder =>
        {
            ContactsFolder.Put(folder, PeerStore.FileName, ContactsFolder.WithContacts(version));
            if (keys)
            {
                ContactsFolder.PutKeys(folder);
            }
        };
    }

    private static Action<string> Files(string name, int version, bool keys)
    {
        return folder =>
        {
            ContactsFolder.Put(folder, name, ContactsFolder.Empty(version));
            if (keys)
            {
                ContactsFolder.PutKeys(folder);
            }
        };
    }

    private static Action<string> WithRequest(Func<DecisionRequest> request)
    {
        return folder =>
        {
            ContactsFolder.PutKeys(folder);
            ContactsFolder.PutRequest(folder, request());
        };
    }
}
