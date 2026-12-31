using System.Runtime.Versioning;
using System.Text;
using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Core.Intake;
using Verdict.Core.Messages;
using Verdict.Core.Relay;
using Verdict.Core.Tests;
using Verdict.Core.Tests.Identity;
using Verdict.Identity;
using Verdict.Tests.Shared;

namespace Verdict.Desktop.Tests;

/// <summary>Job 711: questions pushed from Context into <c>intake/</c> become drafts (AC-2), survive a restart
/// (AC-3), are sent from the Propose form with their id and source (AC-4); refused files and folders (AC-5), ignored
/// names and the per-scan limit (AC-6), the intake loop (AC-7) and no listener in the sources (AC-9).</summary>
public sealed class IntakeTests : IDisposable
{
    internal const string Invalid = "The pushed question is not valid.";

    private readonly Solo solo = new();

    public void Dispose()
    {
        solo.Dispose();
    }

    // AC-2: a valid file becomes one draft asked by this instance, with the question, options and source; the file
    // is gone; nothing is enqueued and no relay is contacted.
    [Fact]
    public void TakeIntake_ValidFile_MakesOneDraft()
    {
        string path = solo.Drop("a1.json", Pushed("Which database?", "SQLite", "Postgres"));

        Assert.Equal(1, solo.App.TakeIntake());

        RequestView draft = Assert.Single(solo.App.Drafts);
        Assert.Equal(RequestStatus.Draft, draft.Status);
        Assert.True(draft.IsMine);
        Assert.Equal("Which database?", draft.Question);
        Assert.Equal(["o1", "o2"], draft.Options.Select(option => option.Id));
        Assert.Equal(["SQLite", "Postgres"], draft.Options.Select(option => option.Title));
        Assert.Equal(["fast"], draft.Options[0].Pros);
        Assert.Equal(["new"], draft.Options[0].Cons);
        Assert.Equal("Projects/Queue.md", draft.ContextNote);
        Assert.Equal("q-12", draft.ContextKey);
        StoredRequest stored = Assert.Single(new RequestStore(solo.Folder).Load());
        Assert.Equal(solo.App.OwnId, stored.Record.Asker.Value);
        Assert.Equal("q-12", stored.Record.ContextSource?.QuestionKey);
        Assert.False(File.Exists(path));
        Assert.Empty(solo.App.Sent);
        Assert.Empty(solo.App.Inbox);
        Assert.Empty(new FileOutboxStore(solo.Folder).Items);
        Assert.Equal(0, solo.App.IntakeRefusedCount);
        Assert.Equal(0, solo.Handler.Calls);
    }

    // AC-3: after the app is opened again on the same folder the draft and its source are still there.
    [Fact]
    public void Draft_SurvivesRestart()
    {
        solo.Drop("a1.json", Pushed("Which database?", "SQLite"));
        Assert.Equal(1, solo.App.TakeIntake());
        string key = Assert.Single(solo.App.Drafts).Key;

        VerdictApp reopened = solo.Reopen();

        RequestView draft = Assert.Single(reopened.Drafts);
        Assert.Equal(key, draft.Key);
        Assert.Equal("Which database?", draft.Question);
        Assert.Equal("Projects/Queue.md", draft.ContextNote);
        Assert.Equal("q-12", draft.ContextKey);
    }

    // AC-4: the Propose form sends the draft after adding an option and a decider: an Open request with the draft's id
    // and source, no draft left, and the peer's request payload holds no source. A refused send (one option)
    // leaves the draft unchanged.
    [Fact]
    public async Task SendDraft_OpensItWithIdAndSource_PayloadHasNoSource()
    {
        using Network net = new();
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Network.Introduce(alice, bob);
        string intake = Path.Combine(net.FolderOf("Alice"), PushedQuestions.FolderName);
        Directory.CreateDirectory(intake);
        string file = Path.Combine(intake, "a1.json");
        File.WriteAllBytes(file, Pushed("Which database?", "SQLite"));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(intake, Solo.OwnerFolder);
            File.SetUnixFileMode(file, Solo.OwnerFile);
        }

        Assert.Equal(1, alice.TakeIntake());
        RequestView draft = Assert.Single(alice.Drafts);
        byte[] before = RequestRecords.ToBytes(StoredDraft(net.FolderOf("Alice")).Record);

        ProposeDraft form = ProposeDraft.From(draft);
        Assert.Equal(draft.Key, form.DraftKey);
        Assert.Equal(["SQLite", ""], form.Options.Select(option => option.Title));
        form.Options.RemoveAt(1);
        form.Deciders.Add(bob.OwnId);
        (string? refusedKey, string? refusal) = alice.Send(form);
        Assert.Null(refusedKey);
        Assert.NotNull(refusal);
        Assert.Equal(before, RequestRecords.ToBytes(StoredDraft(net.FolderOf("Alice")).Record));
        Assert.Single(alice.Drafts);
        Assert.Empty(alice.Sent);
        Assert.Empty(new FileOutboxStore(net.FolderOf("Alice")).Items);

        form.Options.Add(new OptionDraft { Title = "Postgres" });
        (string? key, string? error) = alice.Send(form);

        Assert.Null(error);
        RequestView sent = Assert.Single(alice.Sent);
        Assert.Equal(key, sent.Key);
        Assert.Equal(draft.Id, sent.Id);
        Assert.Equal(RequestStatus.Open, sent.Status);
        Assert.Equal("Projects/Queue.md", sent.ContextNote);
        Assert.Equal("q-12", sent.ContextKey);
        Assert.Empty(alice.Drafts);
        StoredRequest stored = Assert.Single(new RequestStore(net.FolderOf("Alice")).Load());
        Assert.Equal("q-12", stored.Record.ContextSource?.QuestionKey);

        OutboxItem item = Assert.Single(new FileOutboxStore(net.FolderOf("Alice")).Items);
        InstanceKeys bobKeys = Keys(net.FolderOf("Bob"));
        PeerBook bobBook = new(bobKeys.Identity("Bob"));
        bobBook.Add(Keys(net.FolderOf("Alice")).Identity("Alice"));
        OpenedMessage opened = Instances.Envelope.Open(bobKeys, bobBook, item.Blob);
        Assert.Equal(RequestMessages.Kind, opened.Kind);
        string payload = Encoding.UTF8.GetString(opened.Payload);
        Assert.Contains("Which database?", payload, StringComparison.Ordinal);
        Assert.DoesNotContain("contextSource", payload, StringComparison.Ordinal);
        Assert.DoesNotContain("Projects/Queue.md", payload, StringComparison.Ordinal);
        Assert.DoesNotContain("q-12", payload, StringComparison.Ordinal);

        await Network.PollAsync(alice, bob);
        RequestView received = Assert.Single(bob.Inbox);
        Assert.Equal(draft.Id, received.Id);
        Assert.Null(received.ContextNote);
        Assert.Equal(0, bob.RefusedCount);
    }

    [Fact]
    public void DiscardDraft_RemovesIt_UnknownKeyRefused()
    {
        solo.Drop("a1.json", Pushed("Which database?"));
        Assert.Equal(1, solo.App.TakeIntake());
        string key = Assert.Single(solo.App.Drafts).Key;

        Assert.Null(solo.App.DiscardDraft(key));

        Assert.Empty(solo.App.Drafts);
        Assert.Empty(new RequestStore(solo.Folder).Load());
        Assert.Equal(RequestService.DraftUnknown, solo.App.DiscardDraft(key));
        ProposeDraft form = new() { DraftKey = key, Question = "Q?" };
        Assert.Equal(RequestService.DraftUnknown, solo.App.Send(form).Error);
    }

    // AC-5: a file with invalid JSON is deleted, makes no draft and counts with the fixed text.
    [Fact]
    public void InvalidFile_DeletedAndCounted()
    {
        string path = solo.Drop("bad.json", Encoding.UTF8.GetBytes("{\"version\":1,"));

        Assert.Equal(0, solo.App.TakeIntake());

        Assert.False(File.Exists(path));
        Assert.Empty(solo.App.Drafts);
        Assert.Equal(1, solo.App.IntakeRefusedCount);
        Assert.Equal(Invalid, solo.App.LastIntakeRefusal);
        Assert.Equal(0, solo.App.TakeIntake());
        Assert.Equal(1, solo.App.IntakeRefusedCount);
    }

    // AC-5: a symbolic link is left in place, makes no draft and is counted once over two scans.
    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void Link_KeptAndCountedOnce()
    {
        string target = Path.Combine(solo.Folder, "elsewhere.json");
        File.WriteAllBytes(target, Pushed("Linked?"));
        File.SetUnixFileMode(target, Solo.OwnerFile);
        solo.EnsureIntake();
        string link = Path.Combine(solo.IntakePath, "a1.json");
        File.CreateSymbolicLink(link, target);

        Assert.Equal(0, solo.App.TakeIntake());
        Assert.Equal(0, solo.App.TakeIntake());

        Assert.NotNull(new FileInfo(link).LinkTarget);
        Assert.Empty(solo.App.Drafts);
        Assert.Equal(1, solo.App.IntakeRefusedCount);
        Assert.Equal("The pushed file is a link.", solo.App.LastIntakeRefusal);
    }

    // AC-5: a 0644 file is left in place and counted once; once it is 0600 and rewritten the next scan takes it.
    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void GroupReadableFile_KeptUntilFixed()
    {
        string path = solo.Drop("a1.json", Pushed("Open to group?"));
        File.SetUnixFileMode(path, Solo.OwnerFile | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        Assert.Equal(0, solo.App.TakeIntake());
        Assert.Equal(0, solo.App.TakeIntake());

        Assert.True(File.Exists(path));
        Assert.Empty(solo.App.Drafts);
        Assert.Equal(1, solo.App.IntakeRefusedCount);
        Assert.Equal("The pushed file grants access to group or others.", solo.App.LastIntakeRefusal);

        File.SetUnixFileMode(path, Solo.OwnerFile);
        File.WriteAllBytes(path, Pushed("Owner-only now, and longer?"));

        Assert.Equal(1, solo.App.TakeIntake());
        Assert.Equal("Owner-only now, and longer?", Assert.Single(solo.App.Drafts).Question);
        Assert.False(File.Exists(path));
        Assert.Equal(1, solo.App.IntakeRefusedCount);
    }

    // AC-5: an intake folder with mode 0750 is refused as a whole: its valid file stays, no draft, counted once over
    // two scans, the mode is not narrowed; after it is set to 0700 the next scan takes the file.
    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void GroupOpenFolder_RefusedUntilFixed()
    {
        string path = solo.Drop("a1.json", Pushed("In an open folder?"));
        UnixFileMode open = Solo.OwnerFolder | UnixFileMode.GroupRead | UnixFileMode.GroupExecute;
        File.SetUnixFileMode(solo.IntakePath, open);

        Assert.Equal(0, solo.App.TakeIntake());
        Assert.Equal(0, solo.App.TakeIntake());

        Assert.True(File.Exists(path));
        Assert.Empty(solo.App.Drafts);
        Assert.Equal(1, solo.App.IntakeRefusedCount);
        Assert.Equal(IntakeFolder.NotOwnerOnly, solo.App.LastIntakeRefusal);
        Assert.Equal(open, File.GetUnixFileMode(solo.IntakePath));

        File.SetUnixFileMode(solo.IntakePath, Solo.OwnerFolder);

        Assert.Equal(1, solo.App.TakeIntake());
        Assert.Single(solo.App.Drafts);
        Assert.Equal(1, solo.App.IntakeRefusedCount);
    }

    // Review nit (security 1): a taken file that cannot be deleted (here a 0500 folder) is counted once and makes
    // no second draft on the next scan.
    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void UndeletableFile_CountedOnce_NoSecondDraft()
    {
        string path = solo.Drop("a1.json", Pushed("Read-only folder?"));
        File.SetUnixFileMode(solo.IntakePath, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            Assert.Equal(1, solo.App.TakeIntake());
            Assert.Equal(0, solo.App.TakeIntake());

            Assert.True(File.Exists(path));
            Assert.Single(solo.App.Drafts);
            Assert.Equal(1, solo.App.IntakeRefusedCount);
            Assert.Equal(IntakeFolder.NotDeleted, solo.App.LastIntakeRefusal);
        }
        finally
        {
            File.SetUnixFileMode(solo.IntakePath, Solo.OwnerFolder);
        }
    }

    // AC-5: a missing intake folder is created owner-only.
    [Fact]
    public void MissingFolder_CreatedOwnerOnly()
    {
        Assert.False(Directory.Exists(solo.IntakePath));

        Assert.Equal(0, solo.App.TakeIntake());

        Assert.True(Directory.Exists(solo.IntakePath));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(Solo.OwnerFolder, File.GetUnixFileMode(solo.IntakePath));
        }

        Assert.Equal(0, solo.App.IntakeRefusedCount);
    }

    // AC-6: names that fail IsFileName are ignored and kept.
    [Fact]
    public void OtherNames_IgnoredAndKept()
    {
        string[] names = ["a1.tmp", ".hidden.json", "a.b.json", "a1.json.tmp", "A1.JSON"];
        foreach (string name in names)
        {
            solo.Drop(name, Pushed("Ignored?"));
        }

        Assert.Equal(0, solo.App.TakeIntake());

        Assert.All(names, name => Assert.True(File.Exists(Path.Combine(solo.IntakePath, name))));
        Assert.Empty(solo.App.Drafts);
        Assert.Equal(0, solo.App.IntakeRefusedCount);
    }

    // AC-6: with 101 valid files one scan takes 100 and the next the last.
    [Fact]
    public void Scan_TakesAtMost100Files()
    {
        for (int i = 0; i <= 100; i++)
        {
            solo.Drop($"f{i:D3}.json", Pushed($"Question {i}?"));
        }

        Assert.Equal(100, solo.App.TakeIntake());
        Assert.Equal(["f100.json"], Directory.GetFiles(solo.IntakePath).Select(Path.GetFileName));
        Assert.Equal(1, solo.App.TakeIntake());
        Assert.Empty(Directory.GetFiles(solo.IntakePath));
        Assert.Equal(101, solo.App.Drafts.Count);
    }

    // AC-6: remembered kept refusals are skipped without counting towards the limit: with 3 of them and 100 valid
    // files one scan takes all 100 (the kept ones are files over the size limit, kept on every platform).
    [Fact]
    public void Scan_KeptRefusalsDoNotCountTowardsTheLimit()
    {
        byte[] tooLarge = new byte[PushedQuestions.MaxFileBytes + 1];
        for (int i = 0; i < 3; i++)
        {
            solo.Drop($"a{i}.json", tooLarge);
        }

        Assert.Equal(0, solo.App.TakeIntake());
        Assert.Equal(3, solo.App.IntakeRefusedCount);
        Assert.Equal(IntakeFolder.TooLarge, solo.App.LastIntakeRefusal);
        for (int i = 0; i < 100; i++)
        {
            solo.Drop($"f{i:D3}.json", Pushed($"Question {i}?"));
        }

        Assert.Equal(100, solo.App.TakeIntake());

        Assert.Equal(100, solo.App.Drafts.Count);
        Assert.Equal(3, solo.App.IntakeRefusedCount);
        Assert.Equal(3, Directory.GetFiles(solo.IntakePath).Length);
    }

    // Job 731 AC-5: one entry over the listing cap makes no draft and counts "too many entries" once, over two
    // scans; every entry stays.
    [Fact]
    public void OverListingCap_CountedOnce_EntriesKept()
    {
        DropIgnored(IntakeFolder.MaxEntriesPerScan + 1);

        Assert.Equal(0, solo.App.TakeIntake());

        Assert.Equal(1, solo.App.IntakeRefusedCount);
        Assert.Equal(IntakeFolder.TooManyEntries, solo.App.LastIntakeRefusal);
        Assert.Equal(0, solo.App.TakeIntake());
        Assert.Equal(1, solo.App.IntakeRefusedCount);
        Assert.Equal(IntakeFolder.MaxEntriesPerScan + 1, Directory.GetFiles(solo.IntakePath).Length);
        Assert.Empty(solo.App.Drafts);
    }

    // Job 731 AC-6: exactly the listing cap counts no refusal.
    [Fact]
    public void AtListingCap_NoRefusal()
    {
        DropIgnored(IntakeFolder.MaxEntriesPerScan);

        Assert.Equal(0, solo.App.TakeIntake());

        Assert.Equal(0, solo.App.IntakeRefusedCount);
        Assert.Null(solo.App.LastIntakeRefusal);
    }

    // AC-7: the intake loop takes a file dropped while the app runs once the clock is advanced by the interval,
    // without a relay URL.
    [Fact]
    public void Start_IntakeLoop_TakesDroppedFileWithoutRelay()
    {
        Assert.Null(solo.App.RelayUrl);
        solo.App.Start();
        Waits.Until(() => Directory.Exists(solo.IntakePath), "the first intake scan creates the folder");
        solo.Drop("a1.json", Pushed("Dropped while running?"));

        solo.Clock.Advance(TimeSpan.FromSeconds(5));

        Waits.Until(() => solo.App.Drafts.Count == 1, "one draft is listed");
        Assert.Equal("Dropped while running?", solo.App.Drafts[0].Question);
        Assert.Equal(0, solo.Handler.Calls);
        solo.App.Stop();
    }

    // AC-9: no socket, HttpListener or Kestrel host in the desktop, the service or the identity sources.
    [Fact]
    public void Sources_AddNoListener()
    {
        string[] banned = ["Socket", "HttpListener", "Kestrel", "TcpListener", "UdpClient", "WebApplication"];
        foreach (string project in new[] { "Verdict.Desktop", "Verdict.Requests", "Verdict.Identity" })
        {
            string folder = Path.Combine(RepoRoot(), "src", project);
            string[] files = Directory.GetFiles(folder, "*.*", SearchOption.AllDirectories)
                .Where(file => file.EndsWith(".cs", StringComparison.Ordinal)
                    || file.EndsWith(".razor", StringComparison.Ordinal)
                    || file.EndsWith(".csproj", StringComparison.Ordinal))
                .Where(file => !file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar,
                        StringComparison.Ordinal)
                    && !file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar,
                        StringComparison.Ordinal))
                .ToArray();

            Assert.NotEmpty(files);
            foreach (string file in files)
            {
                string text = File.ReadAllText(file);
                Assert.All(banned, word => Assert.DoesNotContain(word, text, StringComparison.Ordinal));
            }
        }
    }

    /// <summary>A pushed question from Projects/Queue.md, key q-12; the first option has a pro and a con.</summary>
    internal static byte[] Pushed(string question, params string[] titles)
    {
        List<PushedOption> options = titles
            .Select((title, index) => index == 0
                ? new PushedOption(title, ["fast"], ["new"])
                : new PushedOption(title, [], []))
            .ToList();
        return PushedQuestions.Write(new PushedQuestion(
            question, new ContextSource("Projects/Queue.md", "q-12"), options));
    }

    /// <summary>Empty files <c>x0000.tmp</c>, … that <see cref="PushedQuestions.IsFileName"/> ignores.</summary>
    private void DropIgnored(int count)
    {
        for (int i = 0; i < count; i++)
        {
            solo.Drop($"x{i:D4}.tmp", []);
        }
    }

    private static StoredRequest StoredDraft(string folder)
    {
        return Assert.Single(new RequestStore(folder).Load(), stored => stored.Record.Status == RequestStatus.Draft);
    }

    private static InstanceKeys Keys(string folder)
    {
        return new KeyStore(Instances.Curve, new FixedRandomSource(99)).LoadOrCreate(folder);
    }

    private static string RepoRoot()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Verdict.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }
}
