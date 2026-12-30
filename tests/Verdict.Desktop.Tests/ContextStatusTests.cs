using System.Runtime.Versioning;
using Verdict.Core;
using Verdict.Core.Intake;
using Verdict.Core.Tests;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 1105: the status file of a question from Context follows its request (AC-1, AC-2, AC-5), holds nothing
/// private (AC-7), exists only for this instance's own questions from Context (AC-8), and is brought up to date after a
/// failed write (AC-10) and when the app opens (AC-11).</summary>
public sealed class ContextStatusTests : IDisposable
{
    private readonly Solo solo = new();

    public void Dispose()
    {
        solo.Dispose();
    }

    // AC-1, AC-5: draft, open, decided, reopened (round 2 with a due date), undecided.
    [Fact]
    public void States_FollowTheRequest()
    {
        string id = TakeDraft();
        AssertStatus(Status(id), QuestionState.Draft, 1);
        Assert.Equal(("Projects/Queue.md", "q-12"), (Status(id).Source.Note, Status(id).Source.QuestionKey));
        Assert.Equal(solo.Clock.GetUtcNow(), Status(id).Updated);

        solo.Clock.Advance(TimeSpan.FromMinutes(1));
        string key = SendDraft();
        AssertOpen(Status(id), 1, 0, 1, null);
        Assert.Equal(solo.Clock.GetUtcNow(), Status(id).Updated);

        Assert.Null(solo.App.GiveVerdict(key, "o1", null));
        AssertStatus(Status(id), QuestionState.Decided, 1);

        DateTimeOffset due = solo.Clock.GetUtcNow().AddDays(2);
        Assert.Null(solo.App.Reopen(key, due));
        AssertOpen(Status(id), 2, 0, 1, due);

        solo.Clock.Advance(TimeSpan.FromDays(2));
        solo.App.CheckDeadlines();
        AssertStatus(Status(id), QuestionState.Undecided, 2);
    }

    // AC-1: a discarded draft.
    [Fact]
    public void DiscardDraft_Discarded()
    {
        string id = TakeDraft();

        Assert.Null(solo.App.DiscardDraft(Assert.Single(solo.App.Drafts).Key));

        AssertStatus(Status(id), QuestionState.Discarded, 1);
    }

    // Job 1112, AC-3: withdrawing writes the status file at once, without opening the app again.
    [Fact]
    public void Withdraw_Withdrawn()
    {
        string id = TakeDraft();
        string key = SendDraft();
        AssertOpen(Status(id), 1, 0, 1, null);

        Assert.Null(solo.App.Withdraw(key, "zz-reason"));

        AssertStatus(Status(id), QuestionState.Withdrawn, 1);
        Assert.DoesNotContain("zz-reason", Raw(solo.Folder), StringComparison.Ordinal);
    }

    // AC-1: a withdrawn record saved while the app was closed (its status file was never written) gets it on start.
    [Fact]
    public void Withdrawn_WrittenWhenTheAppOpens()
    {
        string id = TakeDraft();
        SendDraft();
        RequestStore store = new(solo.Folder);
        StoredRequest stored = Assert.Single(store.Load());
        DecisionRequest request = DecisionRequest.FromRecord(stored.Record, solo.Clock);
        request.Withdraw();
        store.Save([WithRecord(stored, request.ToRecord())]);

        solo.Reopen();

        AssertStatus(Status(id), QuestionState.Withdrawn, 1);
    }

    // AC-1, AC-5: the old decision stays "decided" while the superseding request is open, and "superseded" once that
    // is decided, also after it is reopened.
    [Fact]
    public void Superseded_OnceTheNewRequestIsDecided()
    {
        string id = TakeDraft();
        string old = SendDraft();
        Assert.Null(solo.App.GiveVerdict(old, "o1", null));
        ProposeDraft form = new() { Question = "Again?", Supersedes = old, SupersedesRound = 1 };
        form.Options[0].Title = "Yes";
        form.Options[1].Title = "No";
        form.Deciders.Add(solo.App.OwnId);
        (string? key, string? error) = solo.App.Send(form);
        Assert.Null(error);
        AssertStatus(Status(id), QuestionState.Decided, 1);

        Assert.Null(solo.App.GiveVerdict(key!, "o1", null));
        AssertStatus(Status(id), QuestionState.Superseded, 1);

        Assert.Null(solo.App.Reopen(key!, null));
        AssertStatus(Status(id), QuestionState.Superseded, 1);
        Assert.Equal([id + ".json"], Names(solo.Folder));
    }

    // AC-2, AC-5, AC-8: three deciders and one received verdict, with and without a deadline; an escalated request
    // stays open with its past due date; the peers get no file.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Open_CountsVerdictsAndNamesTheDueDate(bool deadline)
    {
        using Trio trio = new();
        string folder = trio.Net.FolderOf("Alice");
        DateTimeOffset? due = deadline ? trio.Net.Clock.GetUtcNow().AddDays(3) : null;
        ProposeDraft form = Form(trio, "Which database?", "SQLite", "Postgres");
        form.Rule = DecisionRule.AllAgree;
        form.Deciders.AddRange([trio.A.OwnId, trio.B.OwnId, trio.C.OwnId]);
        form.Deadline = due;
        form.Outcome = DeadlineOutcome.Escalate;
        string key = Send(trio.A, form);
        string id = trio.A.Find(key)!.Id;
        AssertOpen(Read(folder, id), 1, 0, 3, due);

        await Network.PollAsync(trio.A, trio.B, trio.C);
        Assert.Null(trio.B.GiveVerdict(key, "o1", null));
        await Network.PollAsync(trio.B, trio.A);
        AssertOpen(Read(folder, id), 1, 1, 3, due);

        trio.Net.Clock.Advance(TimeSpan.FromDays(4));
        trio.A.CheckDeadlines();
        AssertOpen(Read(folder, id), 1, 1, 3, due);
        Assert.False(Directory.Exists(StatusPath(trio.Net.FolderOf("Bob"))));
        Assert.False(Directory.Exists(StatusPath(trio.Net.FolderOf("Carol"))));
    }

    // AC-5: an accepted option change starts round 2 with no verdict given.
    [Fact]
    public async Task AcceptedSuggestion_NextRoundWithoutVerdicts()
    {
        using Trio trio = new();
        (string key, string id, string suggestion) = await SuggestedAsync(trio);
        AssertOpen(Read(trio.Net.FolderOf("Alice"), id), 1, 1, 2, null);

        Assert.Null(trio.A.AcceptSuggestion(key, suggestion));

        AssertOpen(Read(trio.Net.FolderOf("Alice"), id), 2, 0, 2, null);
    }

    // AC-7: no question, context, option, reason, comment, name or participant id is in the file, in any state.
    [Fact]
    public async Task Files_HoldNothingPrivate()
    {
        using Trio trio = new();
        string folder = trio.Net.FolderOf("Alice");
        List<string> files = [];
        (string key, string id, string suggestion) = await SuggestedAsync(trio, () => files.Add(Raw(folder)));
        files.Add(Raw(folder));
        Assert.Null(trio.A.Comment(key, "zz-comment"));
        Assert.Null(trio.A.AcceptSuggestion(key, suggestion));
        files.Add(Raw(folder));
        await Network.PollAsync(trio.A, trio.B);
        Assert.Null(trio.A.GiveVerdict(key, "o1", "zz-reason"));
        Assert.Null(trio.B.GiveVerdict(key, "o1", "zz-reason"));
        await Network.PollAsync(trio.B, trio.A);
        files.Add(Raw(folder));
        Assert.Equal(QuestionState.Decided, Read(folder, id).State);

        string[] hidden =
        [
            "zz-", "Alice", "Bob", "Carol", trio.A.OwnId, trio.B.OwnId, trio.C.OwnId, "o1", "o2", suggestion,
        ];
        Assert.Equal(4, files.Count);
        Assert.All(files, file =>
        {
            Assert.Contains(id, file, StringComparison.Ordinal);
            Assert.All(hidden, text => Assert.DoesNotContain(text, file, StringComparison.OrdinalIgnoreCase));
        });
    }

    // AC-8: a request made in Verdict gets no file, neither here nor at the peers.
    [Fact]
    public async Task NoContextSource_NoFile()
    {
        using Trio trio = new();

        await trio.AskAsync();

        foreach (string name in new[] { "Alice", "Bob", "Carol" })
        {
            Assert.False(Directory.Exists(StatusPath(trio.Net.FolderOf(name))));
        }
    }

    // AC-10: with the folder open to group the user's action and a peer's verdict still count; CheckDeadlines writes
    // the file once the folder is owner-only again.
    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public async Task FailedWrite_ActionsCount_RetriedByCheckDeadlines()
    {
        using Trio trio = new();
        string folder = trio.Net.FolderOf("Alice");
        ProposeDraft form = Form(trio, "Which database?", "SQLite", "Postgres");
        form.Rule = DecisionRule.AllAgree;
        form.Deciders.AddRange([trio.A.OwnId, trio.B.OwnId, trio.C.OwnId]);
        File.SetUnixFileMode(StatusPath(folder), Solo.OwnerFolder | UnixFileMode.GroupRead);

        string key = Send(trio.A, form);
        await Network.PollAsync(trio.A, trio.B);
        Assert.Null(trio.B.GiveVerdict(key, "o1", null));
        await Network.PollAsync(trio.B, trio.A);

        Assert.Equal(0, trio.A.RefusedCount);
        Assert.Single(Assert.Single(new RequestStore(folder).Load()).Record.Verdicts);
        string id = trio.A.Find(key)!.Id;
        Assert.Equal(QuestionState.Draft, Read(folder, id).State);

        File.SetUnixFileMode(StatusPath(folder), Solo.OwnerFolder);
        trio.A.CheckDeadlines();

        AssertOpen(Read(folder, id), 1, 1, 3, null);
    }

    // AC-10: a draft taken and discarded while nothing could be written is written as discarded by the next commit.
    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void FailedWrite_DiscardedDraft_WrittenByTheNextCommit()
    {
        Directory.CreateDirectory(StatusPath(solo.Folder));
        File.SetUnixFileMode(StatusPath(solo.Folder), Solo.OwnerFolder | UnixFileMode.GroupRead);
        string id = TakeDraft();
        Assert.Null(solo.App.DiscardDraft(Assert.Single(solo.App.Drafts).Key));
        Assert.Empty(Names(solo.Folder));

        File.SetUnixFileMode(StatusPath(solo.Folder), Solo.OwnerFolder);
        string next = TakeDraft();

        AssertStatus(Status(id), QuestionState.Discarded, 1);
        AssertStatus(Status(next), QuestionState.Draft, 1);
    }

    // AC-11: opening the app writes a missing file again.
    [Fact]
    public void Open_MissingFile_Written()
    {
        string id = TakeDraft();
        File.Delete(FileOf(solo.Folder, id));

        solo.Reopen();

        AssertStatus(Status(id), QuestionState.Draft, 1);
    }

    // AC-11: opening the app turns the draft file of a request that is gone into "discarded".
    [Fact]
    public void Open_DraftNoLongerStored_Discarded()
    {
        string id = TakeDraft();
        new RequestStore(solo.Folder).Save([]);

        solo.Reopen();

        AssertStatus(Status(id), QuestionState.Discarded, 1);
    }

    // AC-11: a file that is right keeps its bytes, although the clock moved.
    [Fact]
    public void Open_NothingChanged_FileKept()
    {
        string id = TakeDraft();
        byte[] before = File.ReadAllBytes(FileOf(solo.Folder, id));
        solo.Clock.Advance(TimeSpan.FromHours(1));

        solo.Reopen();
        solo.App.CheckDeadlines();

        Assert.Equal(before, File.ReadAllBytes(FileOf(solo.Folder, id)));
    }

    private static string StatusPath(string folder)
    {
        return Path.Combine(folder, "context-status");
    }

    private static string FileOf(string folder, string id)
    {
        return Path.Combine(StatusPath(folder), id + ".json");
    }

    private static string[] Names(string folder)
    {
        return Directory.GetFileSystemEntries(StatusPath(folder)).Select(entry => Path.GetFileName(entry)).ToArray();
    }

    private static string Raw(string folder)
    {
        return File.ReadAllText(Assert.Single(Directory.GetFileSystemEntries(StatusPath(folder))));
    }

    private static QuestionStatus Read(string folder, string id)
    {
        return QuestionStatuses.Read(File.ReadAllBytes(FileOf(folder, id)));
    }

    private static void AssertStatus(QuestionStatus status, QuestionState state, int round)
    {
        Assert.Equal((state, round), (status.State, status.Round));
        Assert.Null(status.VerdictsGiven);
        Assert.Null(status.VerdictsNeeded);
        Assert.Null(status.Due);
    }

    private static void AssertOpen(QuestionStatus status, int round, int given, int needed, DateTimeOffset? due)
    {
        Assert.Equal((QuestionState.Open, round), (status.State, status.Round));
        Assert.Equal((given, needed, due), (status.VerdictsGiven, status.VerdictsNeeded, status.Due));
    }

    /// <summary>Pushes a question into Alice's intake folder and gives the Propose form of its draft, without
    /// people.</summary>
    private static ProposeDraft Form(Trio trio, string question, params string[] options)
    {
        string intake = Path.Combine(trio.Net.FolderOf("Alice"), PushedQuestions.FolderName);
        Directory.CreateDirectory(intake);
        string file = Path.Combine(intake, "a1.json");
        File.WriteAllBytes(file, IntakeTests.Pushed(question, options));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(intake, Solo.OwnerFolder);
            File.SetUnixFileMode(file, Solo.OwnerFile);
        }

        Assert.Equal(1, trio.A.TakeIntake());
        return ProposeDraft.From(Assert.Single(trio.A.Drafts));
    }

    private static string Send(VerdictApp app, ProposeDraft form)
    {
        (string? key, string? error) = app.Send(form);
        Assert.Null(error);
        return key!;
    }

    /// <summary>A question from Context with distinctive texts, decided by Alice and Bob: Bob's verdict is in, and
    /// Carol's suggestion to rename an option waits for Alice.</summary>
    private static async Task<(string Key, string Id, string Suggestion)> SuggestedAsync(
        Trio trio, Action? drafted = null)
    {
        ProposeDraft form = Form(trio, "zz-question?", "zz-first", "zz-second");
        drafted?.Invoke();
        form.Context = "zz-context";
        form.Rule = DecisionRule.AllAgree;
        form.Deciders.AddRange([trio.A.OwnId, trio.B.OwnId]);
        form.Consulted.Add(trio.C.OwnId);
        string key = Send(trio.A, form);
        await Network.PollAsync(trio.A, trio.B, trio.C);
        Assert.Null(trio.B.GiveVerdict(key, "o1", "zz-reason"));
        Assert.Null(trio.C.Suggest(key, new SuggestionDraft
        {
            Change = SuggestionChange.RenameOption, OptionId = "o2", Old = "zz-second", Text = "zz-third",
        }));
        await Network.PollAsync(trio.B, trio.C, trio.A);
        RequestView view = trio.A.Find(key)!;
        return (key, view.Id, Assert.Single(view.Suggestions).Id);
    }

    private static StoredRequest WithRecord(StoredRequest stored, RequestRecord record)
    {
        return new StoredRequest
        {
            Record = record,
            At = stored.At,
            Revision = stored.Revision,
            CommentIds = stored.CommentIds,
            Answered = stored.Answered,
            OwnVerdict = stored.OwnVerdict,
            Deliveries = stored.Deliveries,
            Reminded = stored.Reminded,
            Reopened = stored.Reopened,
        };
    }

    private QuestionStatus Status(string id)
    {
        return Read(solo.Folder, id);
    }

    /// <summary>Pushes a question and takes it; gives the draft's id.</summary>
    private string TakeDraft()
    {
        solo.Drop("a1.json", IntakeTests.Pushed("Which database?", "SQLite", "Postgres"));
        Assert.Equal(1, solo.App.TakeIntake());
        return Assert.Single(solo.App.Drafts).Id;
    }

    /// <summary>Sends the one draft with this instance as its only decider; gives the key.</summary>
    private string SendDraft()
    {
        ProposeDraft form = ProposeDraft.From(Assert.Single(solo.App.Drafts));
        form.Deciders.Add(solo.App.OwnId);
        return Send(solo.App, form);
    }
}
