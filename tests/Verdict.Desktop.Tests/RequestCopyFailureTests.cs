using System.Text.Json.Nodes;
using Bunit;
using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Core.Relay;
using Verdict.Core.Tests.Identity;
using Verdict.Identity;
using Verdict.Tests.Shared;

namespace Verdict.Desktop.Tests;

/// <summary>Job 751: a save stopped because the one-time copy of an older <c>requests.json</c> cannot be written
/// names the copy as the cause. The copy is blocked by a folder at <c>requests.v4.json.new</c>, which fails the same
/// way on every OS. Every poll is awaited, so nothing here waits on background work except the page render
/// (bounded by <see cref="Wait.Limit"/>).</summary>
public sealed class RequestCopyFailureTests : IDisposable
{
    private const int Older = 4;

    private const string German =
        "Die Sicherungskopie der Anfragedatei konnte nicht geschrieben werden, daher wurde die Änderung nicht "
        + "gespeichert.";

    private readonly Network net = new();
    private readonly Pages pages = new();
    private readonly VerdictApp bob;
    private VerdictApp alice;

    public RequestCopyFailureTests()
    {
        alice = net.Open("Alice", 1);
        bob = net.Open("Bob", 2);
        Network.Introduce(alice, bob);
    }

    private string Folder => net.FolderOf("Alice");

    private string RequestsPath => Path.Combine(Folder, RequestStore.FileName);

    private string CopyPath => Path.Combine(Folder, RequestStore.CopyFileName(Older));

    private string Block => CopyPath + ".new";

    public void Dispose()
    {
        pages.Dispose();
        net.Dispose();
    }

    // AC-1: the store throws RequestCopyException with exactly the fixed text; requests.json keeps its bytes and
    // neither the copy nor requests.json.new exists afterwards.
    [Fact]
    public async Task Save_CopyBlocked_ThrowsCopyExceptionAndWritesNothing()
    {
        await AskAsync();
        byte[] older = MakeOlder();
        Directory.CreateDirectory(Block);
        RequestStore store = new(Folder);
        IReadOnlyList<StoredRequest> loaded = store.Load();

        RequestCopyException error = Assert.Throws<RequestCopyException>(() => store.Save(loaded));

        Assert.Equal(RequestService.CopyFailed, error.Message);
        Assert.Equal(
            "The backup copy of the request file could not be written, so the change was not saved.", error.Message);
        Assert.Null(error.InnerException);
        Assert.Equal(older, File.ReadAllBytes(RequestsPath));
        Assert.False(File.Exists(CopyPath));
        Assert.False(File.Exists(RequestsPath + ".new"));
        Assert.False(Directory.Exists(RequestsPath + ".new"));

        // The copy is tried again on the next save of the same store.
        Directory.Delete(Block);
        store.Save(loaded);
        Assert.Equal(older, File.ReadAllBytes(CopyPath));
        Assert.Equal(RequestStore.Version, VersionOnDisk());
    }

    // AC-2, AC-3: a comment returns CopyFailed (not SaveFailed) with the request, the file and the outbox
    // unchanged; with the block gone the same comment is saved, the copy holds the old bytes and the file is
    // the current version.
    [Fact]
    public async Task Comment_CopyBlocked_ReturnsCopyFailedThenSavesOnceUnblocked()
    {
        string key = await AskAsync();
        byte[] older = MakeOlder();
        Directory.CreateDirectory(Block);
        alice = Restart();
        long revision = alice.Find(key)!.Revision;
        List<string> outbox = OutboxIds();

        string? failed = alice.Comment(key, "One more thing.");

        Assert.Equal(RequestService.CopyFailed, failed);
        Assert.NotEqual(RequestService.SaveFailed, failed);
        Assert.Empty(alice.Find(key)!.Comments);
        Assert.Equal(revision, alice.Find(key)!.Revision);
        Assert.Equal(outbox, OutboxIds());
        Assert.Equal(older, File.ReadAllBytes(RequestsPath));
        Assert.False(File.Exists(CopyPath));

        Directory.Delete(Block);
        Assert.Null(alice.Comment(key, "One more thing."));

        Assert.Equal(older, File.ReadAllBytes(CopyPath));
        Assert.Equal(RequestStore.Version, VersionOnDisk());
        Assert.Single(alice.Find(key)!.Comments, comment => comment.Text == "One more thing.");
        Assert.Equal(outbox.Count + 1, OutboxIds().Count);
    }

    // AC-4: with no copy due (a version 5 file), a save that fails for another reason is still SaveFailed.
    [Fact]
    public async Task Comment_SaveBlockedWithNoCopyDue_ReturnsSaveFailed()
    {
        string key = await AskAsync();
        Assert.Equal(RequestStore.Version, VersionOnDisk());
        byte[] before = File.ReadAllBytes(RequestsPath);
        Directory.CreateDirectory(RequestsPath + ".new");

        Assert.Equal(RequestService.SaveFailed, alice.Comment(key, "One more thing."));

        Assert.Empty(alice.Find(key)!.Comments);
        Assert.Equal(before, File.ReadAllBytes(RequestsPath));
        Assert.False(File.Exists(CopyPath));
    }

    // PR #54 nit 1: with a copy due, a requests.json that cannot be read (here: empty, which the store refuses on
    // every OS) keeps its own error: the store throws IdentityException, not RequestCopyException, the action
    // returns SaveFailed, not CopyFailed, and neither the copy nor the file is written.
    [Fact]
    public async Task Comment_MainFileRefusedWithCopyDue_ReturnsSaveFailed()
    {
        string key = await AskAsync();
        MakeOlder();
        alice = Restart();
        RequestStore store = new(Folder);
        IReadOnlyList<StoredRequest> loaded = store.Load();
        File.WriteAllBytes(RequestsPath, []);

        IdentityException error = Assert.Throws<IdentityException>(() => store.Save(loaded));
        Assert.NotEqual(RequestService.CopyFailed, error.Message);
        Assert.Equal(RequestService.SaveFailed, alice.Comment(key, "One more thing."));

        Assert.Empty(alice.Find(key)!.Comments);
        Assert.False(File.Exists(CopyPath));
        Assert.Empty(File.ReadAllBytes(RequestsPath));
    }

    // AC-5: a received comment whose save hits the blocked copy is not taken: it stays on the relay, is not
    // counted as refused and changes nothing; once the copy can be written the next poll takes it.
    [Fact]
    public async Task ReceivedComment_CopyBlocked_StaysOnTheRelay()
    {
        string key = await AskAsync();
        byte[] older = MakeOlder();
        Directory.CreateDirectory(Block);
        alice = Restart();
        int refused = alice.RefusedCount;
        RelayClient mailbox = net.ClientFor(
            new KeyStore(Instances.Curve, new FixedRandomSource(99)).LoadOrCreate(Folder));
        Assert.Empty(await mailbox.FetchAsync(CancellationToken.None));
        Assert.Null(bob.Comment(key, "Fine by me."));
        await Network.PollAsync(bob);
        Assert.Single(await mailbox.FetchAsync(CancellationToken.None));

        await Network.PollAsync(alice);

        Assert.Single(await mailbox.FetchAsync(CancellationToken.None));
        Assert.Equal(refused, alice.RefusedCount);
        Assert.Empty(alice.Find(key)!.Comments);
        Assert.Equal(older, File.ReadAllBytes(RequestsPath));
        Assert.False(File.Exists(CopyPath));

        Directory.Delete(Block);
        await Network.PollAsync(alice);

        Assert.Empty(await mailbox.FetchAsync(CancellationToken.None));
        Assert.Equal(refused, alice.RefusedCount);
        Assert.Single(alice.Find(key)!.Comments, comment => comment.Text == "Fine by me.");
        Assert.Equal(older, File.ReadAllBytes(CopyPath));
    }

    // AC-6: the request page shows the text in its error line, in the language of the app.
    [Theory]
    [InlineData(VerdictSettings.LanguageEnglish, RequestService.CopyFailed)]
    [InlineData(VerdictSettings.LanguageGerman, German)]
    public async Task RequestPage_CopyBlocked_ShowsTheTextInTheErrorLine(string language, string expected)
    {
        string key = await AskAsync();
        MakeOlder();
        Directory.CreateDirectory(Block);
        alice = Restart();
        Assert.Null(alice.SetLanguage(language));
        IRenderedComponent<RequestPage> page = pages.Render<RequestPage>(alice, p => p.Add(x => x.Key, key));
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("textarea.comment-text")), Wait.Limit);

        page.Find("textarea.comment-text").Change("One more thing.");
        page.Find("button.send-comment").Click();

        page.WaitForAssertion(
            () => Assert.Equal(expected, page.Find(".comment-error").TextContent), Wait.Limit);
        Assert.Equal("alert", page.Find(".comment-error").GetAttribute("role"));
        Assert.Empty(page.FindAll(".comment .text"));
    }

    /// <summary>Alice asks Bob (single owner) and both poll once.</summary>
    private async Task<string> AskAsync()
    {
        ProposeDraft draft = new() { Question = "Which database?", Rule = DecisionRule.SingleOwner };
        draft.Options[0].Title = "SQLite";
        draft.Options[1].Title = "Postgres";
        draft.Deciders.Add(bob.OwnId);
        (string? key, string? error) = alice.Send(draft);
        Assert.Null(error);
        await Network.PollAsync(alice, bob);
        return key!;
    }

    /// <summary>Rewrites Alice's <c>requests.json</c> as a version 4 file (as <c>DeadlineReminderTests</c> does: the
    /// version lowered and <c>reopened</c> removed) and returns its bytes.</summary>
    private byte[] MakeOlder()
    {
        JsonObject file = JsonNode.Parse(File.ReadAllText(RequestsPath))!.AsObject();
        Assert.Equal(RequestStore.Version, (int)file["version"]!);
        file["version"] = Older;
        foreach (JsonNode? entry in file["requests"]!.AsArray())
        {
            // Job 996: droppedComments came with version 7.
            Assert.True(entry!.AsObject().Remove("droppedComments"));
            // Job 826: suggestions and argumentsChangedAt came with version 6.
            Assert.True(entry!["record"]!.AsObject().Remove("suggestions"));
            Assert.True(entry["record"]!.AsObject().Remove("argumentsChangedAt"));
            Assert.True(entry!.AsObject().Remove("reopened"));
        }

        File.WriteAllText(RequestsPath, file.ToJsonString());
        return File.ReadAllBytes(RequestsPath);
    }

    /// <summary>Alice again on her data folder, so she loads the file as it is now; another seed than her first
    /// one, so the ids she makes are new.</summary>
    private VerdictApp Restart()
    {
        return net.Reopen(alice, 11, null);
    }

    private int VersionOnDisk()
    {
        return (int)JsonNode.Parse(File.ReadAllText(RequestsPath))!["version"]!;
    }

    private List<string> OutboxIds()
    {
        return new FileOutboxStore(Folder).Items.Select(item => item.Id).ToList();
    }
}
