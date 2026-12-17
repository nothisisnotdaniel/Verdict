using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using Verdict.Core.Tests;
using Verdict.Core.Tests.Identity;
using Verdict.Identity;
using Verdict.Tests.Shared;

namespace Verdict.Desktop.Tests;

/// <summary>Job 753: <see cref="VerdictApp.TakeIntake"/> scans and deletes outside the app lock (AC-1, AC-2), two
/// calls never overlap (AC-3), <c>Changed</c> is raised outside both locks (AC-4), a failed save keeps the files
/// (AC-5), the drafts keep their order (AC-6) and the test hooks stay internal (AC-8). Every wait names a state and
/// is bounded by <see cref="Waits.BackgroundWorkLimit"/>; every test releases the held hook in <c>finally</c>.</summary>
public sealed class IntakeLockTests : IDisposable
{
    private readonly HeldIntake held = new();
    private readonly Solo solo;

    public IntakeLockTests()
    {
        solo = new Solo(held.On);
    }

    public void Dispose()
    {
        held.Release();
        solo.Dispose();
        held.Dispose();
    }

    // AC-1: while the scan is held before it reads a file, the lists, the counters and a saving action on another
    // thread all return; after the release the file is taken.
    [Fact]
    public async Task ScanHeldBeforeRead_OtherCallsReturn()
    {
        solo.Drop("a.json", IntakeTests.Pushed("Earlier?"));
        Assert.Equal(1, solo.App.TakeIntake());
        string earlier = Assert.Single(solo.App.Drafts).Key;
        string path = solo.Drop("b.json", IntakeTests.Pushed("Which database?"));
        held.HoldRead("b.json");
        try
        {
            Task<int> take = Task.Run(solo.App.TakeIntake);
            Waits.Until(() => held.Entered, "the hook was entered for the read of b.json");

            Task<OtherCalls> others = Task.Run(() => OtherCalls.Run(solo.App, earlier));
            Waits.Until(() => others.IsCompleted, "the calls on the other thread are completed");
            OtherCalls seen = await others;
            Assert.Equal(1, seen.Drafts);
            Assert.Equal(0, seen.Refused);
            Assert.Null(seen.LastRefusal);
            Assert.Null(seen.Discard);
            Assert.False(take.IsCompleted);
            Assert.True(File.Exists(path));

            held.Release();
            Waits.Until(() => take.IsCompleted, "the TakeIntake task is completed");
            Assert.Equal(1, await take);
        }
        finally
        {
            held.Release();
        }

        Assert.Equal("Which database?", Assert.Single(solo.App.Drafts).Question);
        Assert.False(File.Exists(path));
        Assert.Equal(["a.json", "b.json"], held.Reads);
        Assert.Equal(0, solo.Handler.Calls);
    }

    // AC-2: while the delete of a taken file is held, its draft is already listed and saved, and the other calls
    // return; after the release the file is gone.
    [Fact]
    public async Task DeleteHeld_DraftAlreadySaved_OtherCallsReturn()
    {
        solo.Drop("a.json", IntakeTests.Pushed("Earlier?"));
        Assert.Equal(1, solo.App.TakeIntake());
        string earlier = Assert.Single(solo.App.Drafts).Key;
        string path = solo.Drop("b.json", IntakeTests.Pushed("Which database?"));
        held.HoldDelete("b.json");
        try
        {
            Task<int> take = Task.Run(solo.App.TakeIntake);
            Waits.Until(() => held.Entered, "the hook was entered for the delete of b.json");

            Assert.Equal(["Earlier?", "Which database?"], solo.App.Drafts.Select(draft => draft.Question).Order());
            Assert.Equal(
                ["Earlier?", "Which database?"],
                new RequestStore(solo.Folder).Load().Select(stored => stored.Record.Question).Order());
            Assert.True(File.Exists(path));

            Task<OtherCalls> others = Task.Run(() => OtherCalls.Run(solo.App, earlier));
            Waits.Until(() => others.IsCompleted, "the calls on the other thread are completed");
            OtherCalls seen = await others;
            Assert.Equal(2, seen.Drafts);
            Assert.Equal(0, seen.Refused);
            Assert.Null(seen.LastRefusal);
            Assert.Null(seen.Discard);
            Assert.False(take.IsCompleted);

            held.Release();
            Waits.Until(() => take.IsCompleted, "the TakeIntake task is completed");
            Assert.Equal(1, await take);
        }
        finally
        {
            held.Release();
        }

        Assert.Equal("Which database?", Assert.Single(solo.App.Drafts).Question);
        Assert.False(File.Exists(path));
        Assert.Equal(0, solo.App.IntakeRefusedCount);
        Assert.Equal(0, solo.Handler.Calls);
    }

    // AC-3: a second call that starts while the first is held before its delete makes no second draft: the intake
    // lock keeps scan, save and delete one unit.
    [Fact]
    public async Task TwoCalls_OneFile_OneDraft()
    {
        string path = solo.Drop("a.json", IntakeTests.Pushed("Which database?"));
        held.HoldDelete("a.json");
        using ManualResetEventSlim started = new();
        int secondMade = -1;
        Thread second = new(() =>
        {
            started.Set();
            secondMade = solo.App.TakeIntake();
        })
        {
            IsBackground = true,
        };
        try
        {
            Task<int> first = Task.Run(solo.App.TakeIntake);
            Waits.Until(() => held.Entered, "the hook was entered for the delete of a.json");
            second.Start();
            Waits.Until(() => started.IsSet, "the second call was started");

            // The second call now waits: for the intake lock, or (were there none) in the hook after it read and
            // saved the file a second time, which the asserts below would show.
            Waits.Until(
                () => (second.ThreadState & ThreadState.WaitSleepJoin) != 0,
                "the thread of the second call is waiting");
            Assert.Equal(["a.json"], held.Reads);

            held.Release();
            Waits.Until(
                () => first.IsCompleted && !second.IsAlive, "both TakeIntake calls are completed");
            Assert.Equal(1, await first + Volatile.Read(ref secondMade));
        }
        finally
        {
            held.Release();
        }

        Assert.Single(solo.App.Drafts);
        Assert.Single(new RequestStore(solo.Folder).Load());
        Assert.False(File.Exists(path));
        Assert.Equal(["a.json"], held.Reads);
        Assert.Equal(0, solo.Handler.Calls);
    }

    // AC-4: a Changed handler can run TakeIntake on another thread and wait for it (the event is raised outside
    // the intake lock and the app lock); one event per call that took a file or counted a refusal, none otherwise.
    [Fact]
    public void Changed_RaisedOutsideTheLocks_OncePerCallThatChangedSomething()
    {
        int raised = 0;
        int nested = -1;
        solo.App.Changed += () =>
        {
            if (Interlocked.Increment(ref raised) == 1)
            {
                Task<int> inner = Task.Run(solo.App.TakeIntake);
                Waits.Until(() => inner.IsCompleted, "the TakeIntake task of the Changed handler is completed");
                nested = inner.GetAwaiter().GetResult();
            }
        };

        solo.Drop("a.json", IntakeTests.Pushed("Which database?"));
        Assert.Equal(1, solo.App.TakeIntake());
        Assert.Equal(1, Volatile.Read(ref raised));
        Assert.Equal(0, nested);

        solo.Drop("bad.json", Encoding.UTF8.GetBytes("{\"version\":1,"));
        Assert.Equal(0, solo.App.TakeIntake());
        Assert.Equal(2, Volatile.Read(ref raised));

        Assert.Equal(0, solo.App.TakeIntake());
        Assert.Equal(2, Volatile.Read(ref raised));
        Assert.Single(solo.App.Drafts);
        Assert.Equal(1, solo.App.IntakeRefusedCount);
        Assert.Equal(0, solo.Handler.Calls);
    }

    // AC-5: when requests.json cannot be saved, no draft is made, the file is unchanged, the valid files stay (only
    // the invalid one is deleted and counted); once saving works again both are taken.
    [Fact]
    public void SaveFails_FilesKept_TakenOnceSavingWorks()
    {
        // One save first (a draft taken and discarded), so requests.json exists and its bytes can be compared.
        solo.Drop("first.json", IntakeTests.Pushed("Earlier?"));
        Assert.Equal(1, solo.App.TakeIntake());
        Assert.Null(solo.App.DiscardDraft(Assert.Single(solo.App.Drafts).Key));
        held.Clear();
        string requests = Path.Combine(solo.Folder, "requests.json");
        byte[] before = File.ReadAllBytes(requests);
        string a = solo.Drop("a.json", IntakeTests.Pushed("A?"));
        string b = solo.Drop("b.json", IntakeTests.Pushed("B?"));
        string bad = solo.Drop("c.json", Encoding.UTF8.GetBytes("{\"version\":1,"));

        // JsonFile.Write deletes requests.json.new with File.Delete first, which throws for a directory.
        string blocker = requests + ".new";
        Directory.CreateDirectory(blocker);
        File.WriteAllBytes(Path.Combine(blocker, "x"), [1]);
        try
        {
            Assert.Equal(0, solo.App.TakeIntake());

            Assert.Empty(solo.App.Drafts);
            Assert.Equal(before, File.ReadAllBytes(requests));
            Assert.True(File.Exists(a));
            Assert.True(File.Exists(b));
            Assert.False(File.Exists(bad));
            Assert.Equal(["c.json"], held.Deletes);
            Assert.Equal(1, solo.App.IntakeRefusedCount);
            Assert.Equal(IntakeTests.Invalid, solo.App.LastIntakeRefusal);
        }
        finally
        {
            Directory.Delete(blocker, recursive: true);
        }

        Assert.Equal(2, solo.App.TakeIntake());

        Assert.False(File.Exists(a));
        Assert.False(File.Exists(b));
        Assert.Equal(["A?", "B?"], solo.App.Drafts.Select(draft => draft.Question));
        Assert.Equal(["A?", "B?"], new RequestStore(solo.Folder).Load().Select(stored => stored.Record.Question));
        Assert.Equal(1, solo.App.IntakeRefusedCount);
        Assert.Equal(0, solo.Handler.Calls);
    }

    // AC-6: the drafts of one scan are listed in ordinal file-name order, whatever order the files were dropped
    // in, and their ids are two draws of the random source, one after the other, in that order.
    [Fact]
    public void OneScan_DraftsInFileNameOrder_IdsDrawnInThatOrder()
    {
        solo.Drop("b.json", IntakeTests.Pushed("B?"));
        solo.Drop("a.json", IntakeTests.Pushed("A?"));

        Assert.Equal(2, solo.App.TakeIntake());

        IReadOnlyList<RequestView> drafts = solo.App.Drafts;
        Assert.Equal(["A?", "B?"], drafts.Select(draft => draft.Question));
        IReadOnlyList<StoredRequest> stored = new RequestStore(solo.Folder).Load();
        Assert.Equal(["A?", "B?"], stored.Select(entry => entry.Record.Question));
        Assert.Equal(drafts.Select(draft => draft.Id), stored.Select(entry => entry.Record.Id));

        // Solo's first instance draws from FixedRandomSource(7); each draw of 16 bytes is one step of it.
        FixedRandomSource replay = new(7);
        List<string> sequence = [];
        for (int i = 0; i < 200; i++)
        {
            sequence.Add(Base64Url.EncodeToString(replay.GetBytes(16)));
        }

        int first = sequence.IndexOf(drafts[0].Id);
        Assert.True(first >= 0, "The id of the first draft is a draw of the fake random source.");
        Assert.Equal(first + 1, sequence.IndexOf(drafts[1].Id));
        Assert.Equal(0, solo.Handler.Calls);
    }

    // AC-8: the two hooks are internal and null unless a test sets them, no production source names them, and the
    // public members and constants of IntakeFolder are the ones before this job.
    [Fact]
    public void Hooks_InternalAndUnsetInProduction_PublicMembersUnchanged()
    {
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public
            | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        foreach (string name in new[] { "BeforeRead", "BeforeDelete" })
        {
            PropertyInfo hook = Assert.Single(typeof(IntakeFolder).GetProperties(All), item => item.Name == name);
            Assert.Equal(typeof(Action<string>), hook.PropertyType);
            Assert.True(hook.GetMethod!.IsAssembly);
            Assert.True(hook.SetMethod!.IsAssembly);
        }

        IntakeFolder plain = new(solo.Folder);
        Assert.Null(plain.BeforeRead);
        Assert.Null(plain.BeforeDelete);

        string[] publicMembers = typeof(IntakeFolder)
            .GetMembers(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Where(member => member is not MethodInfo { IsSpecialName: true })
            .Select(member => member.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            [
                ".ctor", "Delete", "FolderPath", "MaxEntriesPerScan", "MaxFilesPerScan", "NotDeleted",
                "NotOwnerOnly", "Scan", "TooLarge", "TooManyEntries",
            ],
            publicMembers);
        Assert.Equal(100, IntakeFolder.MaxFilesPerScan);
        Assert.Equal(1000, IntakeFolder.MaxEntriesPerScan);
        Assert.Equal("The intake folder is not owner-only.", IntakeFolder.NotOwnerOnly);
        Assert.Equal("The pushed file is too large.", IntakeFolder.TooLarge);
        Assert.Equal("The pushed file could not be deleted.", IntakeFolder.NotDeleted);
        Assert.Equal("The intake folder holds too many entries.", IntakeFolder.TooManyEntries);

        string separator = Path.DirectorySeparatorChar.ToString();
        string[] naming = Directory.GetFiles(RepoFiles.PathOf("src"), "*.*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal)
                || file.EndsWith(".razor", StringComparison.Ordinal))
            .Where(file => !file.Contains(separator + "obj" + separator, StringComparison.Ordinal)
                && !file.Contains(separator + "bin" + separator, StringComparison.Ordinal))
            .Where(file =>
            {
                string text = File.ReadAllText(file);
                return text.Contains("BeforeRead", StringComparison.Ordinal)
                    || text.Contains("BeforeDelete", StringComparison.Ordinal);
            })
            .Select(file => Path.GetFileName(file))
            .ToArray();
        Assert.Equal(["IntakeFolder.cs"], naming);
    }

    /// <summary>What the calls of AC-1 and AC-2 returned on the other thread.</summary>
    private sealed class OtherCalls
    {
        public required int Drafts { get; init; }

        public required int Refused { get; init; }

        public required string? LastRefusal { get; init; }

        public required string? Discard { get; init; }

        public static OtherCalls Run(VerdictApp app, string draftKey)
        {
            return new OtherCalls
            {
                Drafts = app.Drafts.Count,
                Refused = app.IntakeRefusedCount,
                LastRefusal = app.LastIntakeRefusal,
                Discard = app.DiscardDraft(draftKey),
            };
        }
    }

    /// <summary>An intake folder whose hooks record every read and delete by file name and can hold one of them
    /// until the test releases it.</summary>
    private sealed class HeldIntake : IDisposable
    {
        private readonly ManualResetEventSlim release = new();
        private readonly ConcurrentQueue<string> reads = new();
        private readonly ConcurrentQueue<string> deletes = new();
        private volatile string? holdRead;
        private volatile string? holdDelete;
        private volatile bool entered;

        /// <summary>True once the held read or delete has reached its hook.</summary>
        public bool Entered => entered;

        public string[] Reads => [.. reads];

        public string[] Deletes => [.. deletes];

        public IntakeFolder On(string dataFolder)
        {
            return new IntakeFolder(dataFolder)
            {
                BeforeRead = name => Reached(reads, name, holdRead),
                BeforeDelete = name => Reached(deletes, name, holdDelete),
            };
        }

        public void HoldRead(string name)
        {
            holdRead = name;
        }

        public void HoldDelete(string name)
        {
            holdDelete = name;
        }

        /// <summary>Forgets the reads and deletes recorded so far.</summary>
        public void Clear()
        {
            reads.Clear();
            deletes.Clear();
        }

        public void Release()
        {
            release.Set();
        }

        public void Dispose()
        {
            release.Dispose();
        }

        private void Reached(ConcurrentQueue<string> seen, string name, string? hold)
        {
            seen.Enqueue(name);
            if (string.Equals(name, hold, StringComparison.Ordinal))
            {
                entered = true;
                release.Wait();
            }
        }
    }
}
