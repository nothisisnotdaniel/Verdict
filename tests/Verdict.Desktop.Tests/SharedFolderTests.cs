using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Core.Relay;
using Verdict.Core.Tests.Identity;
using Verdict.Identity;
using Verdict.Tests.Shared;

namespace Verdict.Desktop.Tests;

/// <summary>Job 1159: two programs on Bob's data folder. <c>one</c> and <c>two</c> are two instances on it, each with
/// its own state in memory; Alice asks. Every wait is for a named state; the fake clock moves by the sync interval.
/// </summary>
public sealed class SharedFolderTests : IDisposable
{
    private static readonly TimeSpan SyncInterval = TimeSpan.FromSeconds(2);

    private static readonly DateTimeOffset FarAhead = new(2099, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan LongWait = TimeSpan.FromSeconds(60);

    private readonly Network net = new();
    private readonly RelaySwitch switchOne = new();
    private readonly RelaySwitch switchTwo = new();
    private readonly VerdictApp alice;
    private readonly VerdictApp one;
    private readonly VerdictApp two;

    public SharedFolderTests()
    {
        alice = net.Open("Alice", 1);
        one = net.Open("Bob", 2, relaySwitch: switchOne);
        Network.Introduce(alice, one);
        two = net.Open("Bob", 12, relaySwitch: switchTwo);
        Assert.Equal(one.OwnId, two.OwnId);
        Assert.Single(two.Peers);
    }

    public void Dispose()
    {
        net.Dispose();
    }

    // AC-1: whichever program fetched the request, the other one shows it after one sync interval, without a restart
    // and without a poll of its own (the relay is out of its reach).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARequestFetchedByOneAppearsInTheOther(bool firstFetches)
    {
        (VerdictApp fetcher, VerdictApp other, RelaySwitch cut) =
            firstFetches ? (one, two, switchTwo) : (two, one, switchOne);
        cut.Down = true;
        string key = Ask();
        await alice.PollOnceAsync(CancellationToken.None);
        ConcurrentQueue<string> seen = Seen(other, () => other.Inbox.Count == 1);
        StartAndSettle(other);
        PollUntil(fetcher, () => fetcher.Inbox.Count == 1);
        Assert.Empty(other.Inbox);

        net.Clock.Advance(SyncInterval);

        Waits.Until(() => !seen.IsEmpty, "Changed with the request in the other app's Inbox");
        Assert.Equal(key, Assert.Single(other.Inbox).Key);
        Assert.Equal(0, other.RefusedCount);
    }

    // AC-5: each kind of change reaches the other program after one sync interval, with Changed.
    [Theory]
    [InlineData("comment")]
    [InlineData("answer")]
    [InlineData("contact")]
    [InlineData("name")]
    [InlineData("own request")]
    [InlineData("delivery")]
    public async Task AChangeSavedByOneIsInTheViewsOfTheOther(string kind)
    {
        string key = await AskAndTakeAsync();
        switchTwo.Down = true;
        StartAndSettle(two);
        Waits.Until(() => two.RelayState == RelayState.Offline, "the other app's first poll failed");
        (Action change, Func<bool> shown) = Change(kind, key);
        two.Service.SyncFolder();
        Assert.False(shown());
        ConcurrentQueue<string> seen = Seen(two, shown);
        change();
        Assert.False(shown());

        net.Clock.Advance(SyncInterval);

        Waits.Until(() => !seen.IsEmpty, "Changed with the change in the other app's views: " + kind);
    }

    // AC-5: a relay URL set in one program restarts the polling of the other one.
    [Fact]
    public void ANewRelayUrlRestartsThePollingOfTheOther()
    {
        HostSwitch hosts = new();
        VerdictApp third = net.Open("Bob", 22, relaySwitch: hosts);
        StartAndSettle(third);
        Waits.Until(() => hosts.Seen(net.RelayUrl.Host), "the first poll reached the first relay");
        Assert.Null(one.SaveSettings("Bob", "https://second.example/"));
        Assert.False(hosts.Seen("second.example"));

        net.Clock.Advance(SyncInterval);

        Waits.Until(() => hosts.Seen("second.example"), "the other app's poll reached the second relay");
        Assert.Equal("https://second.example/", third.RelayUrl);
    }

    // AC-5: the sync loop runs without a relay URL and ends on Stop.
    [Fact]
    public void TheSyncRunsWithoutARelayUrlAndEndsOnStop()
    {
        Assert.Null(one.SaveSettings("Bob", ""));
        two.Service.SyncFolder();
        Assert.Null(two.RelayUrl);
        int calls = switchTwo.Calls;
        ConcurrentQueue<string> seen = Seen(two, () => two.OwnName == "Robert");
        StartAndSettle(two);
        Assert.Null(one.SaveSettings("Robert", ""));
        Assert.Equal("Bob", two.OwnName);
        net.Clock.Advance(SyncInterval);
        Waits.Until(() => !seen.IsEmpty, "Changed with the new name");

        two.Stop();
        Assert.Null(one.SaveSettings("Rob", ""));
        net.Clock.Advance(SyncInterval * 3);

        Assert.Equal("Robert", two.OwnName);
        Assert.Equal(calls, switchTwo.Calls);
    }

    // AC-5: without a change the sync writes nothing and raises nothing.
    [Fact]
    public async Task WithoutAChangeTheSyncWritesNothing()
    {
        await AskAndTakeAsync();
        two.Service.SyncFolder();
        Dictionary<string, (string Bytes, DateTime At)> before = Snapshot("Bob");
        int changes = 0;
        two.Changed += () => Interlocked.Increment(ref changes);

        two.Service.SyncFolder();
        two.Service.SyncFolder();

        Assert.Equal(before, Snapshot("Bob"));
        Assert.Equal(0, Volatile.Read(ref changes));
    }

    // AC-2: both programs write on two threads each; a third one opened on the folder holds everything.
    [Fact]
    public async Task BothWritingAtOnceLoseNothing()
    {
        VerdictApp first = net.Open("Bob", 32, new RecordingRandomSource(32), inviteReplyLockWait: LongWait);
        VerdictApp second = net.Open("Bob", 42, new RecordingRandomSource(42), inviteReplyLockWait: LongWait);
        string[] keys = Enumerable.Range(0, 6).Select(_ => Ask()).ToArray();
        string[] discussed = Enumerable.Range(0, 6).Select(_ => Ask()).ToArray();
        await Network.PollAsync(alice, first);
        second.Service.SyncFolder();
        string[] cards = new[] { "Carol", "Dave", "Erin", "Frank" }
            .Select((name, index) => net.Open(name, (byte)(50 + index)).OwnCard!)
            .ToArray();
        VerdictApp[] writers = [first, second];
        List<Task> work = [];
        for (int index = 0; index < writers.Length; index++)
        {
            VerdictApp app = writers[index];
            int side = index;
            work.Add(Task.Run(() =>
            {
                for (int item = 0; item < 3; item++)
                {
                    Assert.Null(app.GiveVerdict(keys[(side * 3) + item], "o1", null));
                    Assert.Null(app.Send(Draft($"From {side}-{item}?", alice)).Error);
                }
            }));
            work.Add(Task.Run(() =>
            {
                Assert.Null(app.AddPeer(cards[side * 2]));
                foreach (string key in discussed)
                {
                    Assert.Null(app.Comment(key, "Comment " + side));
                }

                Assert.Null(app.AddPeer(cards[(side * 2) + 1]));
            }));
        }

        await Task.WhenAll(work).WaitAsync(LongWait);

        VerdictApp third = net.Open("Bob", 52);
        Assert.Equal(5, third.Peers.Count);
        Assert.Equal(6, third.Sent.Count);
        Assert.Equal(6, third.Sent.Select(sent => sent.Question).Distinct().Count());
        Assert.Equal(12, third.Inbox.Count);
        Assert.All(keys, key => Assert.Equal("o1", third.Find(key)!.OwnVerdictId));
        // Six answers, twelve comments and six requests, each once.
        List<OutboxItem> items = OutboxOf("Bob");
        Assert.Equal(24, items.Count);
        Assert.Equal(24, items.Select(item => item.Id).Distinct().Count());
        await Network.PollAsync(third, alice);
        Assert.Equal(6, alice.Inbox.Count);
        Assert.All(keys, key => Assert.Equal("o1", alice.Find(key)!.DecidedId));
        Assert.All(discussed, key => Assert.Equal(
            ["Comment 0", "Comment 1"], alice.Find(key)!.Comments.Select(item => item.Text).Order()));
        Assert.Equal(0, alice.RefusedCount + alice.RepeatedVerdictCount);
    }

    // AC-2: the same while both programs take messages.
    [Fact]
    public async Task ReceivingWhileTheOtherWritesLosesNothing()
    {
        VerdictApp first = net.Open("Bob", 32, new RecordingRandomSource(32), inviteReplyLockWait: LongWait);
        VerdictApp second = net.Open("Bob", 42, new RecordingRandomSource(42), inviteReplyLockWait: LongWait);
        string key = Ask();
        await Network.PollAsync(alice, first);
        second.Service.SyncFolder();
        for (int index = 0; index < 5; index++)
        {
            Ask();
        }

        await alice.PollOnceAsync(CancellationToken.None);

        Task[] work = new[] { first, second }.SelectMany((app, side) => new[]
        {
            Task.Run(() => app.PollOnceAsync(CancellationToken.None)),
            Task.Run(() =>
            {
                for (int index = 0; index < 5; index++)
                {
                    Assert.Null(app.Comment(key, $"Comment {side}-{index}"));
                }
            }),
        }).ToArray();
        await Task.WhenAll(work).WaitAsync(LongWait);
        await Network.PollAsync(first, second, alice, first, second);

        VerdictApp third = net.Open("Bob", 52);
        Assert.Equal(6, third.Inbox.Count);
        Assert.Equal(10, third.Find(key)!.Comments.Select(item => item.Text).Distinct().Count());
        Assert.Equal(10, alice.Find(key)!.Comments.Count);
        Assert.Equal(0, first.RefusedCount + second.RefusedCount + alice.RefusedCount);
        Assert.Empty(await WaitingAsync("Bob"));
    }

    // AC-3, AC-9: the first saved answer counts; the same or another option from the other program, or from this one
    // again, saves and queues nothing.
    [Theory]
    [InlineData("o1")]
    [InlineData("o2")]
    public async Task TheFirstSavedAnswerCounts(string late)
    {
        string key = await AskAndTakeAsync();
        two.Service.SyncFolder();
        Assert.Null(one.GiveVerdict(key, "o1", "First."));
        Dictionary<string, (string Bytes, DateTime At)> before = Snapshot("Bob");

        Assert.Equal(VerdictApp.AnsweredElsewhere, two.GiveVerdict(key, late, "Second."));

        Assert.Equal(before, Snapshot("Bob"));
        Assert.Equal("o1", two.Find(key)!.OwnVerdictId);
        Assert.Equal(RequestService.VerdictGiven, two.GiveVerdict(key, late, null));
        Assert.Equal(RequestService.VerdictGiven, one.GiveVerdict(key, late, null));
        Assert.Equal(before, Snapshot("Bob"));
        Assert.Single(OutboxOf("Bob"));
        await Network.PollAsync(two, one, alice);
        Assert.Equal("o1", alice.Find(key)!.DecidedId);
        Assert.Equal(0, alice.RefusedCount + alice.RepeatedVerdictCount);
    }

    // AC-3, AC-9: both answer at the same moment.
    [Fact]
    public async Task BothAnsweringAtOnceGiveOneAnswer()
    {
        string key = await AskAndTakeAsync();
        two.Service.SyncFolder();
        using Barrier together = new(2);

        string?[] results = await Task.WhenAll(
            Task.Run(() => AnswerTogether(one, "o1")), Task.Run(() => AnswerTogether(two, "o2"))).WaitAsync(LongWait);

        Assert.Single(results, result => result is null);
        Assert.Single(results, VerdictApp.AnsweredElsewhere);
        string given = results[0] is null ? "o1" : "o2";
        Assert.Equal((given, given), (one.Service.Find(key)!.OwnVerdictId, two.Service.Find(key)!.OwnVerdictId));
        Assert.Single(OutboxOf("Bob"));
        await Network.PollAsync(one, two, alice);
        Assert.Equal(given, alice.Find(key)!.DecidedId);

        string? AnswerTogether(VerdictApp app, string option)
        {
            Assert.True(together.SignalAndWait(LongWait));
            return app.GiveVerdict(key, option, null);
        }
    }

    // AC-9: the same for the proposer's own decision after an escalated deadline.
    [Fact]
    public async Task TheProposerDecidesOnce()
    {
        VerdictApp other = net.Open("Alice", 11);
        ProposeDraft draft = Draft("Which database?", one);
        draft.Deadline = Network.Start.AddHours(10);
        draft.Outcome = DeadlineOutcome.Escalate;
        string key = Send(draft);
        net.Clock.Advance(TimeSpan.FromHours(10));
        alice.CheckDeadlines();
        other.Service.SyncFolder();
        Assert.True(other.Find(key)!.CanDecideAsAsker);
        Assert.Null(alice.DecideAsAsker(key, "o1"));
        Dictionary<string, (string Bytes, DateTime At)> before = Snapshot("Alice");

        Assert.Equal(VerdictApp.AnsweredElsewhere, other.DecideAsAsker(key, "o2"));

        Assert.Equal(before, Snapshot("Alice"));
        Assert.Equal("o1", other.Find(key)!.DecidedId);
        Assert.Equal(RequestService.VerdictGiven, alice.DecideAsAsker(key, "o2"));
        Assert.Equal(before, Snapshot("Alice"));
    }

    // AC-4: one program answers and closes; the other goes on and sends the answer.
    [Fact]
    public async Task AnAnswerOfAClosedProgramIsSentByTheOther()
    {
        string key = await AskAndTakeAsync();
        Assert.Null(one.GiveVerdict(key, "o2", null));
        one.Dispose();

        await Network.PollAsync(two, alice);

        Assert.Equal("o2", alice.Find(key)!.DecidedId);
        Assert.Equal("o2", two.Find(key)!.OwnVerdictId);
        Assert.Equal(0, two.Undelivered);
    }

    // AC-6: settings another program saved since the last read are kept.
    [Fact]
    public void SavingSettingsKeepsWhatTheOtherSaved()
    {
        Assert.Null(one.SaveUpdateSettings(false, UpdateChannel.Develop, 48));
        Assert.Null(one.SetLanguage(VerdictSettings.LanguageGerman));

        Assert.Null(two.SaveSettings("Robert", "https://other.example/"));

        VerdictSettings saved = new SettingsStore(net.FolderOf("Bob")).Load()!;
        Assert.Equal(("Robert", "https://other.example/"), (saved.Name, saved.RelayUrl));
        Assert.Equal((false, 48), (saved.Updates.Enabled, saved.Updates.IntervalHours));
        Assert.Equal(VerdictSettings.LanguageGerman, saved.Language);

        Assert.Null(one.SaveUpdateSettings(true, UpdateChannel.Release, 12));

        saved = new SettingsStore(net.FolderOf("Bob")).Load()!;
        Assert.Equal(("Robert", "https://other.example/"), (saved.Name, saved.RelayUrl));
        Assert.Equal((true, 12), (saved.Updates.Enabled, saved.Updates.IntervalHours));
        Assert.Equal(VerdictSettings.LanguageGerman, saved.Language);
    }

    // AC-7: with the identity lock held past the wait every action gives up with the fixed text and changes nothing,
    // and a message stays on the relay.
    [Fact]
    public async Task WithTheLockHeldActionsChangeNothing()
    {
        VerdictApp app = net.Open("Bob", 62, inviteReplyLockWait: TimeSpan.Zero);
        string key = Ask();
        await Network.PollAsync(alice, app);
        Ask();
        await alice.PollOnceAsync(CancellationToken.None);
        RelayMessage waiting = Assert.Single(await WaitingAsync("Bob"));
        Dictionary<string, (string Bytes, DateTime At)> before = Snapshot("Bob");

        using (net.HoldLock("Bob"))
        {
            Assert.Equal(RequestService.FolderInUse, app.GiveVerdict(key, "o1", null));
            Assert.Equal(RequestService.FolderInUse, app.ResendVerdict(key));
            Assert.Equal(RequestService.FolderInUse, app.Comment(key, "Fine."));
            Assert.Equal(RequestService.FolderInUse, app.Send(Draft("Q?", alice)).Error);
            Assert.Equal(RequestService.FolderInUse, app.SaveSettings("Robert", ""));
            Assert.Equal(RequestService.FolderInUse, app.SaveUpdateSettings(false, null, 48));
            Assert.False(app.Service.Receive(waiting));
        }

        Assert.Equal(before, Snapshot("Bob"));
        Assert.Equal("Bob", app.OwnName);
        Assert.Null(app.Find(key)!.OwnVerdictId);
        Assert.Equal(waiting.Id, Assert.Single(await WaitingAsync("Bob")).Id);
        await app.PollOnceAsync(CancellationToken.None);
        Assert.Equal(2, app.Inbox.Count);
    }

    // AC-7: while an action waits for the lock, the views can be read.
    [Fact]
    public async Task WhileAnActionWaitsTheViewsCanBeRead()
    {
        PeerStore store = net.PatientPeers("Bob");
        VerdictApp app = net.Open("Bob", 62, peerStore: store, inviteReplyLockWait: LongWait);
        string key = Ask();
        await Network.PollAsync(alice, app);
        int busy = store.LockBusyCount;
        Task<string?> answering;
        using (net.HoldLock("Bob"))
        {
            answering = Task.Run(() => app.GiveVerdict(key, "o1", null));
            Waits.Until(() => store.LockBusyCount > busy, "the answer waits for the identity lock");
            Task<RequestView?> read = Task.Run(() => app.Find(key));
            Waits.Until(() => read.IsCompleted, "a view read on another thread returned");
            Assert.Null((await read)!.OwnVerdictId);
            Assert.False(answering.IsCompleted);
        }

        Waits.Until(() => answering.IsCompleted, "the answer ends after the lock is released");
        Assert.Null(await answering);
        Assert.Equal("o1", app.Find(key)!.OwnVerdictId);
    }

    // AC-8: a due reminder and a due deadline take effect once, though both programs check.
    [Fact]
    public async Task ADueReminderAndADueDeadlineTakeEffectOnce()
    {
        VerdictApp other = net.Open("Alice", 11);
        ProposeDraft draft = Draft("Which database?", one);
        draft.Deadline = Network.Start.AddHours(72);
        string key = Send(draft);
        other.Service.SyncFolder();
        int before = OutboxOf("Alice").Count;

        net.Clock.Advance(TimeSpan.FromHours(48));
        alice.CheckDeadlines();
        other.CheckDeadlines();
        alice.CheckDeadlines();
        Assert.Equal(before + 1, OutboxOf("Alice").Count);

        net.Clock.Advance(TimeSpan.FromHours(24));
        await Task.WhenAll(Task.Run(alice.CheckDeadlines), Task.Run(other.CheckDeadlines)).WaitAsync(LongWait);
        alice.CheckDeadlines();
        other.CheckDeadlines();

        Assert.Equal(before + 2, OutboxOf("Alice").Count);
        Assert.Equal(RequestStatus.Undecided, alice.Find(key)!.Status);
        Assert.Equal(RequestStatus.Undecided, other.Find(key)!.Status);
    }

    // AC-8: an intake file becomes one draft.
    [Fact]
    public async Task AnIntakeFileBecomesOneDraft()
    {
        string intake = Path.Combine(net.FolderOf("Bob"), "intake");
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(intake);
        }
        else
        {
            Directory.CreateDirectory(intake, Solo.OwnerFolder);
        }

        KeyStore.CreateOwnerOnly(Path.Combine(intake, "a1.json"), IntakeTests.Pushed("Q?"));

        int[] taken = await Task.WhenAll(Task.Run(one.TakeIntake), Task.Run(two.TakeIntake)).WaitAsync(LongWait);
        int later = one.TakeIntake() + two.TakeIntake();

        Assert.Equal(1, taken.Sum() + later);
        one.Service.SyncFolder();
        two.Service.SyncFolder();
        Assert.Single(one.Drafts);
        Assert.Single(two.Drafts);
        Assert.Single(net.Open("Bob", 52).Drafts);
    }

    // AC-10: sending again sends the stored option without a reason, and only while the proposer has not taken it.
    [Fact]
    public async Task ResendSendsTheStoredOptionWithoutAReason()
    {
        string key = await AskAndTakeAsync();
        Assert.Equal(RequestService.VerdictNotGiven, two.ResendVerdict(key));
        Assert.Null(one.GiveVerdict(key, "o2", "Because of the writers."));
        await one.PollOnceAsync(CancellationToken.None);
        RelayMessage first = Assert.Single(await WaitingAsync("Alice"));

        Assert.Null(two.ResendVerdict(key));

        await two.PollOnceAsync(CancellationToken.None);
        RelayMessage again = Assert.Single(await WaitingAsync("Alice"), message => message.Id != first.Id);
        Assert.Contains("Because of the writers.", PayloadAtAlice(first), StringComparison.Ordinal);
        string sent = PayloadAtAlice(again);
        Assert.Contains("o2", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("Because", sent, StringComparison.Ordinal);
        await Network.PollAsync(alice, two);
        int queued = OutboxOf("Bob").Count;
        Assert.Equal(RequestService.VerdictGiven, two.ResendVerdict(key));
        Assert.Equal(queued, OutboxOf("Bob").Count);
        Assert.Equal("Because of the writers.", Assert.Single(alice.Find(key)!.DecidedBy).Reason);
    }

    // AC-12: while one program's fetch is on its way the other one does not poll; the message counts once and the
    // answer goes out once.
    [Fact]
    public async Task TwoPollsAtOnceApplyAndSendOnce()
    {
        string key = await AskAndTakeAsync();
        two.Service.SyncFolder();
        Assert.Null(one.GiveVerdict(key, "o1", null));
        string next = Ask();
        await alice.PollOnceAsync(CancellationToken.None);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        switchOne.Hold = release.Task;
        int callsOne = switchOne.Calls;
        int callsTwo = switchTwo.Calls;

        Task polling = Task.Run(() => one.PollOnceAsync(CancellationToken.None));
        Waits.Until(() => switchOne.Calls > callsOne, "the first app's fetch is held");
        await two.PollOnceAsync(CancellationToken.None);
        Assert.Equal(callsTwo, switchTwo.Calls);
        Assert.False(polling.IsCompleted);
        release.SetResult();
        await polling.WaitAsync(LongWait);
        await two.PollOnceAsync(CancellationToken.None);

        Assert.NotNull(one.Find(next));
        Assert.NotNull(two.Find(next));
        Assert.Equal(0, one.RefusedCount + two.RefusedCount);
        Assert.Empty(await WaitingAsync("Bob"));
        Assert.Single(await WaitingAsync("Alice"));
        await alice.PollOnceAsync(CancellationToken.None);
        Assert.Equal(0, alice.RefusedCount + alice.RepeatedVerdictCount);
    }

    // AC-12: a message whose result cannot be saved stays on the relay.
    [Fact]
    public async Task AMessageIsDeletedOnlyAfterItsResultIsSaved()
    {
        string key = Ask();
        await alice.PollOnceAsync(CancellationToken.None);
        BlockedWrites.Block(one);

        await one.PollOnceAsync(CancellationToken.None);

        Assert.Empty(one.Inbox);
        Assert.Single(await WaitingAsync("Bob"));
        BlockedWrites.Allow(one);
        await two.PollOnceAsync(CancellationToken.None);
        Assert.NotNull(two.Find(key));
        Assert.Empty(await WaitingAsync("Bob"));
    }

    // AC-13: a program that stops after a step of the commit leaves both the answer and its message, or neither; what
    // was saved is sent once. Lock and temp files it leaves block nothing.
    [Theory]
    [InlineData((int)CommitStep.JournalWritten, false)]
    [InlineData((int)CommitStep.RequestsSaved, true)]
    [InlineData((int)CommitStep.OutboxSaved, true)]
    public async Task AStopWithinTheCommitLeavesBothOrNeither(int step, bool saved)
    {
        string key = await AskAndTakeAsync();
        one.Service.Commits.AfterStep = reached =>
        {
            if (reached == (CommitStep)step)
            {
                throw new StoppedException();
            }
        };
        Assert.Throws<StoppedException>(() => one.GiveVerdict(key, "o1", null));
        string folder = net.FolderOf("Bob");
        foreach (string name in new[] { "requests.json", "outbox.json", "commit.json" })
        {
            KeyStore.CreateOwnerOnly(Path.Combine(folder, name + "." + new string('a', 32) + ".tmp"), [1]);
        }

        Assert.All(["identity.lock", "relay.lock"], name => Assert.True(File.Exists(Path.Combine(folder, name))));

        await two.PollOnceAsync(CancellationToken.None);

        Assert.Equal(saved ? "o1" : null, two.Find(key)!.OwnVerdictId);
        Assert.False(File.Exists(Path.Combine(folder, RequestCommit.FileName)));
        Assert.Equal(saved ? 1 : 0, (await WaitingAsync("Alice")).Count);
        if (!saved)
        {
            Assert.Null(two.GiveVerdict(key, "o1", null));
        }

        await Network.PollAsync(two, alice);
        Assert.Equal("o1", alice.Find(key)!.DecidedId);
        Assert.Equal(0, alice.RefusedCount + alice.RepeatedVerdictCount);
    }

    // AC-14: the program that did not make the invite leaves its reply on the relay; the one that made it adds the
    // contact, and both have it.
    [Fact]
    public async Task AnInviteReplyWaitsForTheProgramThatMadeTheInvite()
    {
        VerdictApp carol = net.Open("Carol", 3);
        Assert.Null(await one.CreateInviteAsync());
        string code = one.Invite!.Code;
        string listed = File.ReadAllText(Path.Combine(net.FolderOf("Bob"), InviteMarkers.FileName));
        Assert.DoesNotContain(code, listed, StringComparison.OrdinalIgnoreCase);
        JsonObject marker = Assert.Single(JsonNode.Parse(listed)!["invites"]!.AsArray())!.AsObject();
        Assert.Equal(["expiresAt", "id"], marker.Select(property => property.Key).Order());
        Assert.Null(await carol.AcceptInviteAsync(code));
        await carol.PollOnceAsync(CancellationToken.None);

        await two.PollOnceAsync(CancellationToken.None);

        Assert.Single(await WaitingAsync("Bob"));
        Assert.Equal(0, two.RefusedCount);
        Assert.Single(two.Peers);

        await one.PollOnceAsync(CancellationToken.None);
        two.Service.SyncFolder();

        Assert.Empty(await WaitingAsync("Bob"));
        Assert.Contains(one.Peers, peer => peer.Id == carol.OwnId);
        Assert.Contains(two.Peers, peer => peer.Id == carol.OwnId);
    }

    // AC-14: once the listed invite has expired, the reply is refused and deleted.
    [Fact]
    public async Task AnInviteReplyIsRefusedOnceTheListedInviteExpired()
    {
        VerdictApp carol = net.Open("Carol", 3);
        Assert.Null(await one.CreateInviteAsync());
        Assert.Null(await carol.AcceptInviteAsync(one.Invite!.Code));
        await Network.PollAsync(carol, two);
        Assert.Single(await WaitingAsync("Bob"));

        net.Clock.Advance(TimeSpan.FromMinutes(60));
        await two.PollOnceAsync(CancellationToken.None);

        Assert.Empty(await WaitingAsync("Bob"));
        Assert.Equal(1, two.RefusedCount);
        Assert.Single(two.Peers);
    }

    // AC-14: a list of invites that cannot be read, or an entry that claims to be open for years, holds a reply back
    // for the lifetime of an invite at most; then it is deleted and later mail comes in.
    [Theory]
    [InlineData("unreadable")]
    [InlineData("far ahead")]
    public async Task ABrokenInviteListHoldsAReplyBackForAnHourAtMost(string kind)
    {
        VerdictApp carol = net.Open("Carol", 3);
        Assert.Null(await one.CreateInviteAsync());
        Assert.Null(await carol.AcceptInviteAsync(one.Invite!.Code));
        await carol.PollOnceAsync(CancellationToken.None);
        string path = Path.Combine(net.FolderOf("Bob"), InviteMarkers.FileName);
        if (kind == "unreadable")
        {
            File.WriteAllText(path, "{");
            await two.PollOnceAsync(CancellationToken.None);
            Assert.Single(await WaitingAsync("Bob"));
            net.Clock.Advance(RequestService.InviteLifetime - TimeSpan.FromSeconds(1));
            await two.PollOnceAsync(CancellationToken.None);
            Assert.Single(await WaitingAsync("Bob"));
            Assert.Equal(0, two.RefusedCount);
            net.Clock.Advance(TimeSpan.FromSeconds(1));
        }
        else
        {
            JsonNode list = JsonNode.Parse(File.ReadAllText(path))!;
            list["invites"]![0]!["expiresAt"] = "2099-01-01T00:00:00.0000000+00:00";
            File.WriteAllText(path, list.ToJsonString());
            Assert.True(new InviteMarkers(net.FolderOf("Bob")).AnyOther([], FarAhead.AddMinutes(-1)));
        }

        await two.PollOnceAsync(CancellationToken.None);

        Assert.Empty(await WaitingAsync("Bob"));
        Assert.Equal(1, two.RefusedCount);
        string key = Ask();
        await Network.PollAsync(alice, two);
        Assert.NotNull(two.Find(key));
    }

    // Security: a relay URL that Settings would refuse is not taken from the file either; nothing is sent to it.
    [Theory]
    [InlineData("http://plain.example/")]
    [InlineData("no address")]
    public void ARelayUrlSettingsWouldRefuseIsNotTakenOver(string url)
    {
        HostSwitch hosts = new();
        VerdictApp third = net.Open("Bob", 22, relaySwitch: hosts);
        StartAndSettle(third);
        Waits.Until(() => hosts.Seen(net.RelayUrl.Host), "the first poll reached the first relay");
        string? before = third.RelayUrl;
        new SettingsStore(net.FolderOf("Bob")).Save(new VerdictSettings("Robert", url));

        third.Service.SyncFolder();
        third.Service.SyncFolder();

        Assert.Equal((before, "Bob"), (third.RelayUrl, third.OwnName));
        Assert.Equal(RequestService.SaveFailed, third.SaveUpdateSettings(false, null, 48));
        Assert.False(hosts.Seen("plain.example"));
        new SettingsStore(net.FolderOf("Bob")).Save(new VerdictSettings("Robert", "https://second.example/"));

        third.Service.SyncFolder();

        Assert.Equal(("https://second.example/", "Robert"), (third.RelayUrl, third.OwnName));
        Waits.Until(() => hosts.Seen("second.example"), "the poll reached the second relay");
    }

    // AC-15: files of the oldest versions open in two programs with all their content, and a change of one reaches
    // the other.
    [Fact]
    public async Task AFolderWithOldFilesOpensInTwoPrograms()
    {
        string key = await AskAndTakeAsync();
        Assert.Null(alice.Comment(key, "Kept."));
        await Network.PollAsync(alice, one);
        Assert.Null(one.Comment(key, "Not sent yet."));
        one.Dispose();
        two.Dispose();
        string folder = net.FolderOf("Bob");
        MakeVersion1(folder);
        byte[] outbox = File.ReadAllBytes(Path.Combine(folder, FileOutboxStore.FileName));

        VerdictApp third = net.Open("Bob", 32);
        VerdictApp fourth = net.Open("Bob", 42);

        foreach (VerdictApp app in new[] { third, fourth })
        {
            Assert.Equal("Kept.", Assert.Single(app.Find(key)!.Comments).Text);
            Assert.Equal(alice.OwnId, Assert.Single(app.Peers).Id);
            Assert.Equal(1, app.Undelivered);
            Assert.False(app.RequestFileUnreadable || app.OutboxFileUnreadable || app.PeerFileUnreadable);
        }

        Assert.Equal(outbox, File.ReadAllBytes(Path.Combine(folder, FileOutboxStore.FileName)));
        Assert.Null(third.GiveVerdict(key, "o1", null));
        fourth.Service.SyncFolder();
        Assert.Equal("o1", fourth.Find(key)!.OwnVerdictId);
        await Network.PollAsync(fourth, alice);
        Assert.Equal("o1", alice.Find(key)!.DecidedId);
        Assert.Equal(["Kept.", "Not sent yet."], alice.Find(key)!.Comments.Select(item => item.Text));
    }

    // AC-17: a request or outbox file that is broken or gone is not written again, and mail stays on the relay, until
    // it can be read.
    [Theory]
    [InlineData("requests.json", true)]
    [InlineData("requests.json", false)]
    [InlineData("outbox.json", true)]
    [InlineData("outbox.json", false)]
    public async Task ABrokenOrMissingFileIsLeftAlone(string name, bool gone)
    {
        string key = await AskAndTakeAsync();
        Assert.Null(one.Comment(key, "Fine."));
        Ask();
        await alice.PollOnceAsync(CancellationToken.None);
        string path = Path.Combine(net.FolderOf("Bob"), name);
        byte[] good = File.ReadAllBytes(path);
        Break(path, gone);

        await one.PollOnceAsync(CancellationToken.None);
        Assert.Equal(RequestService.SaveFailed, one.Comment(key, "More."));
        Assert.Equal(RequestService.SaveFailed, one.GiveVerdict(key, "o1", null));

        Assert.Equal(name == "requests.json", one.RequestFileUnreadable);
        Assert.Equal(name == "outbox.json", one.OutboxFileUnreadable);
        Assert.Equal(gone, !File.Exists(path));
        Assert.True(gone || File.ReadAllText(path) == "{");
        Assert.Single(await WaitingAsync("Bob"));
        Assert.Single(one.Inbox);

        File.WriteAllBytes(path, good);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, Solo.OwnerFile);
        }

        await one.PollOnceAsync(CancellationToken.None);

        Assert.False(one.RequestFileUnreadable || one.OutboxFileUnreadable);
        Assert.Equal(2, one.Inbox.Count);
        Assert.Null(one.GiveVerdict(key, "o1", null));
    }

    // AC-17: a commit file that cannot be read is named itself, not requests.json.
    [Fact]
    public async Task ABrokenCommitFileIsNamedItself()
    {
        string key = await AskAndTakeAsync();
        string path = Path.Combine(net.FolderOf("Bob"), RequestCommit.FileName);
        KeyStore.CreateOwnerOnly(path, "{"u8.ToArray());

        one.Service.SyncFolder();

        Assert.True(one.CommitFileUnreadable);
        Assert.False(one.RequestFileUnreadable || one.OutboxFileUnreadable);
        Assert.Equal(RequestService.SaveFailed, one.GiveVerdict(key, "o1", null));
        Assert.Equal("{", File.ReadAllText(path));

        File.Delete(path);
        one.Service.SyncFolder();

        Assert.False(one.CommitFileUnreadable);
        Assert.Null(one.GiveVerdict(key, "o1", null));
    }

    private static void Break(string path, bool gone)
    {
        if (gone)
        {
            File.Delete(path);
        }
        else
        {
            File.WriteAllText(path, "{");
        }
    }

    /// <summary>Turns the files of <paramref name="folder"/> into those of version 1.</summary>
    private static void MakeVersion1(string folder)
    {
        string requests = Path.Combine(folder, RequestStore.FileName);
        JsonObject file = JsonNode.Parse(File.ReadAllText(requests))!.AsObject();
        file["version"] = 1;
        foreach (JsonNode? entry in file["requests"]!.AsArray())
        {
            Remove(entry!.AsObject(), "droppedComments", "reminded", "reopened");
            Remove(
                entry["record"]!.AsObject(), "suggestions", "argumentsChangedAt", "round", "pastRounds", "supersedes",
                "escalatedAt", "decidedByAsker", "contextSource");
        }

        File.WriteAllText(requests, file.ToJsonString());
        string peers = Path.Combine(folder, PeerStore.FileName);
        JsonNode[] cards = JsonNode.Parse(File.ReadAllText(peers))!["peers"]!.AsArray()
            .Select(peer => peer!["card"]!.DeepClone())
            .ToArray();
        File.WriteAllText(
            peers, new JsonObject { ["version"] = 1, ["peers"] = new JsonArray(cards) }.ToJsonString());
        string settings = Path.Combine(folder, SettingsStore.FileName);
        JsonObject named = JsonNode.Parse(File.ReadAllText(settings))!.AsObject();
        named["version"] = 1;
        Remove(named, "updates", "appearance", "language");
        File.WriteAllText(settings, named.ToJsonString());
    }

    private static void Remove(JsonObject from, params string[] names)
    {
        foreach (string name in names)
        {
            Assert.True(from.Remove(name), name);
        }
    }

    /// <summary>What <paramref name="kind"/> of change the first app saves, and when the second one shows it.</summary>
    private (Action Change, Func<bool> Shown) Change(string kind, string key)
    {
        switch (kind)
        {
            case "comment":
                // On a request of its own: a participant's comment is shown once the proposer has sent it round.
                (string? own, string? error) = one.Send(Draft("Mine?", alice));
                Assert.Null(error);
                return (() => Assert.Null(one.Comment(own!, "Fine.")), () => two.Find(own!)?.Comments.Count == 1);
            case "answer":
                return (() => Assert.Null(one.GiveVerdict(key, "o1", null)),
                    () => two.Find(key)?.OwnVerdictId == "o1");
            case "contact":
                string card = net.Open("Carol", 3).OwnCard!;
                return (() => Assert.Null(one.AddPeer(card)), () => two.Peers.Count == 2);
            case "name":
                return (() => Assert.Null(one.SaveSettings("Robert", net.RelayUrl.AbsoluteUri)),
                    () => two.OwnName == "Robert");
            case "own request":
                return (() => Assert.Null(one.Send(Draft("Mine?", alice)).Error), () => two.Sent.Count == 1);
            default:
                Assert.Null(one.Comment(key, "Fine."));
                return (() => PollUntil(one, () => one.Undelivered == 0), () => two.Undelivered == 0);
        }
    }

    /// <summary>Starts the app and waits for its checks at the start (deadlines and intake), the first of which also
    /// reads the folder: from then on only the clock makes it sync.</summary>
    private static void StartAndSettle(VerdictApp app)
    {
        app.Start();
        Waits.Until(() => app.Service.StartChecks == 2, "the deadline and intake checks of the start ended");
    }

    /// <summary>Notes each <see cref="VerdictApp.Changed"/> that finds <paramref name="shown"/> true.</summary>
    private static ConcurrentQueue<string> Seen(VerdictApp app, Func<bool> shown)
    {
        ConcurrentQueue<string> seen = new();
        app.Changed += () =>
        {
            if (shown())
            {
                seen.Enqueue("changed");
            }
        };
        return seen;
    }

    /// <summary>Polls until <paramref name="done"/>: a poll is skipped while the other app holds the relay lock.
    /// </summary>
    private static void PollUntil(VerdictApp app, Func<bool> done)
    {
        Waits.Until(
            () =>
            {
                app.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
                return done();
            },
            "a poll of its own turn");
    }

    private static ProposeDraft Draft(string question, VerdictApp decider)
    {
        ProposeDraft draft = new() { Question = question, Rule = DecisionRule.SingleOwner };
        draft.Options[0].Title = "SQLite";
        draft.Options[1].Title = "Postgres";
        draft.Deciders.Add(decider.OwnId);
        return draft;
    }

    private string Ask()
    {
        return Send(Draft("Which database?", one));
    }

    private string Send(ProposeDraft draft)
    {
        (string? key, string? error) = alice.Send(draft);
        Assert.Null(error);
        return key!;
    }

    /// <summary>Alice asks and the first app fetches it; the second app has not read the folder again.</summary>
    private async Task<string> AskAndTakeAsync()
    {
        string key = Ask();
        await Network.PollAsync(alice, one);
        Assert.NotNull(one.Find(key));
        return key;
    }

    private List<OutboxItem> OutboxOf(string name)
    {
        return new FileOutboxStore(net.FolderOf(name)).Items.ToList();
    }

    private InstanceKeys KeysOf(string name)
    {
        return new KeyStore(Instances.Curve, new FixedRandomSource(99)).LoadOrCreate(net.FolderOf(name));
    }

    /// <summary>The messages waiting on the relay for <paramref name="name"/>.</summary>
    private async Task<IReadOnlyList<RelayMessage>> WaitingAsync(string name)
    {
        return await net.ClientFor(KeysOf(name)).FetchAsync(CancellationToken.None);
    }

    private string PayloadAtAlice(RelayMessage message)
    {
        InstanceKeys keys = KeysOf("Alice");
        PeerBook book = new PeerStore(net.FolderOf("Alice"), convertOlder: true).Load(keys.Identity("Alice"));
        return Encoding.UTF8.GetString(Instances.Envelope.Open(keys, book, message.Blob).Payload);
    }

    /// <summary>Every file of the folder with its bytes and write time.</summary>
    private Dictionary<string, (string Bytes, DateTime At)> Snapshot(string name)
    {
        return Directory.GetFiles(net.FolderOf(name)).ToDictionary(
            path => Path.GetFileName(path),
            path => (Path.GetExtension(path) == ".lock" ? "" : Convert.ToHexString(File.ReadAllBytes(path)),
                File.GetLastWriteTimeUtc(path)));
    }

    private sealed class StoppedException : Exception;

    /// <summary>Notes the host of every request and answers 503.</summary>
    private sealed class HostSwitch : RelaySwitch
    {
        private readonly ConcurrentDictionary<string, bool> hosts = new();

        public bool Seen(string host)
        {
            return hosts.ContainsKey(host);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            hosts[request.RequestUri!.Host] = true;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
        }
    }
}
