using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Core.Relay;
using Verdict.Core.Tests;
using Verdict.Core.Tests.Identity;
using Verdict.Identity;
using Verdict.Tests.Shared;

namespace Verdict.Desktop.Tests;

/// <summary>Job 1168 AC-3, AC-10, AC-11: a <see cref="RequestService"/> of another program, which does not convert
/// contacts, opens only a new or a ready folder and stops when the folder changes under it.</summary>
public sealed class ContactsRefusalTests : IDisposable
{
    private readonly Network net = new();
    private readonly RelaySwitch relay = new();
    private readonly List<RequestService> services = [];

    private string Folder => net.FolderOf("Dora");

    private string PeersPath => Path.Combine(Folder, PeerStore.FileName);

    public static TheoryData<string, string> RefusedFolders => new()
    {
        { "format 1", PeerStore.NeedsUpdate },
        { "format 2", PeerStore.NeedsUpdate },
        { "keys only", PeerStore.NeedsUpdate },
        { "copy only", PeerStore.ContactsMissing },
        { "damaged", PeerStore.Invalid },
        { "format 4", PeerStore.Invalid },
    };

    public static TheoryData<string, string> ChangesUnderAService => new()
    {
        { "format 1", PeerStore.NeedsUpdate },
        { "format 2", PeerStore.NeedsUpdate },
        { "missing", PeerStore.ContactsMissing },
        { "damaged", PeerStore.Invalid },
        { "format 4", PeerStore.Invalid },
    };

    public void Dispose()
    {
        foreach (RequestService service in services)
        {
            service.Dispose();
        }

        net.Dispose();
    }

    // AC-3, AC-10
    [Theory]
    [MemberData(nameof(RefusedFolders))]
    public void AServiceThatDoesNotConvertRefusesTheFolderAndChangesNothing(string state, string text)
    {
        ContactsFolder.Create(Folder);
        ContactsFolder.PutKeys(Folder);
        if (state == "copy only")
        {
            ContactsFolder.Put(Folder, PeerStore.Version2FileName, ContactsFolder.WithContacts(2));
        }
        else if (state != "keys only")
        {
            Swap(state);
        }

        string[] before = FolderSnapshot.Of(Folder);

        IdentityException error = Assert.Throws<IdentityException>(() => OpenDora());

        Assert.Equal(text, error.Message);
        Assert.Equal(before, FolderSnapshot.Of(Folder));
        Assert.Equal(0, relay.Calls);
    }

    // AC-10: a folder that others may read keeps its mode when it is refused.
    [UnixFact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void ARefusedFolderIsNotNarrowed()
    {
        const UnixFileMode Shared = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        Directory.CreateDirectory(Folder);
        ContactsFolder.PutKeys(Folder);
        Swap("format 2");
        File.SetUnixFileMode(Folder, Shared);

        Assert.Throws<IdentityException>(() => OpenDora());

        Assert.Equal(Shared, File.GetUnixFileMode(Folder));
    }

    // AC-10
    [Fact]
    public void ANewFolderIsMadeReadyAndTheSameHostOpensItAgain()
    {
        string id;
        using (RequestService first = new(net.ServiceOptions("Dora", 4, relay)))
        {
            id = first.OwnId;
            ContactsFolder.AssertNoContacts(Folder);
            Assert.Equal(FolderState.Ready, FolderCheck.Look(Folder));
        }

        using RequestService second = new(net.ServiceOptions("Dora", 5, relay));

        Assert.Equal(id, second.OwnId);
    }

    // AC-11
    [Theory]
    [MemberData(nameof(ChangesUnderAService))]
    public async Task AServiceWhoseFolderChangesRefusesEveryActionUntilAValidFileIsBack(string state, string text)
    {
        VerdictApp alice = net.Open("Alice", 1);
        RequestService dora = OpenDora();
        Assert.Null(dora.SaveSettings("Dora", net.RelayUrl.AbsoluteUri));
        Assert.Null(dora.AddPeer(alice.OwnCard!));
        Assert.Null(alice.AddPeer(dora.OwnCard!));
        PeerView shownAlice = Assert.Single(dora.Peers);
        Assert.Null(alice.Send(Draft("From Alice?", dora.OwnId)).Error);
        await Network.PollAsync(alice);
        await dora.PollOnceAsync(CancellationToken.None);
        string received = Assert.Single(dora.Inbox).Key;
        string sent = dora.Send(Draft("From Dora?", alice.OwnId)).Key!;
        await dora.PollOnceAsync(CancellationToken.None);

        // One message waits at the relay, one in the outbox, and a question of Context in the intake folder.
        Assert.Null(alice.Send(Draft("Waiting?", dora.OwnId)).Error);
        await Network.PollAsync(alice);
        Assert.Null(dora.Comment(sent, "Waits in the outbox."));
        Assert.Equal(1, dora.Undelivered);
        string intake = Path.Combine(Folder, "intake");
        ContactsFolder.Create(intake);
        ContactsFolder.Put(intake, "question.json", IntakeTests.Pushed("From Context?", "One", "Two"));
        RelayClient dorasMail = net.ClientFor(KeysOf("Dora"));
        RelayClient alicesMail = net.ClientFor(KeysOf("Alice"));
        string[] waiting = await IdsIn(dorasMail);
        string[] posted = await IdsIn(alicesMail);
        Assert.Single(waiting);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(await bob.CreateInviteAsync());
        string invite = bob.Invite!.Code;
        byte[] valid = File.ReadAllBytes(PeersPath);
        Swap(state);
        string[] before = FolderSnapshot.Of(Folder);
        int calls = relay.Calls;

        (string Name, Func<Task<string?>> Call)[] actions =
        [
            ("SaveSettings", () => Now(dora.SaveSettings("Dora B", net.RelayUrl.AbsoluteUri))),
            ("SaveHostSettings", () => Now(
                dora.SaveHostSettings(host => new HostSettings(host.Updates, "cream", host.Language)))),
            ("MarkPeerVerified", () => Now(dora.MarkPeerVerified(shownAlice))),
            ("MarkPeerVerifiedAsync", () => dora.MarkPeerVerifiedAsync(shownAlice)),
            ("RemovePeerVerification", () => Now(dora.RemovePeerVerification(alice.OwnId))),
            ("RemovePeerVerificationAsync", () => dora.RemovePeerVerificationAsync(alice.OwnId)),
            ("AddPeer", () => Now(dora.AddPeer(PeerCard.Format(ContactsFolder.Ann)))),
            ("AddPeerAsync", () => dora.AddPeerAsync(PeerCard.Format(ContactsFolder.Ann))),
            ("RemovePeer", () => Now(dora.RemovePeer(alice.OwnId).Refusal)),
            ("RemovePeerAsync", async () => (await dora.RemovePeerAsync(alice.OwnId)).Refusal),
            ("CreateInviteAsync", dora.CreateInviteAsync),
            ("AcceptInviteAsync", () => dora.AcceptInviteAsync(invite)),
            ("Send", () => Now(dora.Send(Draft("Another?", alice.OwnId)).Error)),
            ("DiscardDraft", () => Now(dora.DiscardDraft("unknown"))),
            ("Comment", () => Now(dora.Comment(received, "Text"))),
            ("GiveVerdict", () => Now(dora.GiveVerdict(received, "a", null))),
            ("ResendVerdict", () => Now(dora.ResendVerdict(received))),
            ("DecideAsAsker", () => Now(dora.DecideAsAsker(sent, "a"))),
            ("Withdraw", () => Now(dora.Withdraw(sent, null))),
            ("Reopen", () => Now(dora.Reopen(sent, null))),
            ("Suggest", () => Now(dora.Suggest(
                received, new SuggestionDraft { Change = SuggestionChange.AddOption, Text = "Three" }))),
            ("AcceptSuggestion", () => Now(dora.AcceptSuggestion(sent, "unknown"))),
            ("RejectSuggestion", () => Now(dora.RejectSuggestion(sent, "unknown", null))),
        ];
        foreach ((string name, Func<Task<string?>> call) in actions)
        {
            Assert.Equal((name, text), (name, await call()));
        }

        Assert.Equal(0, dora.TakeIntake());
        dora.CheckDeadlines();
        dora.SyncFolder();
        await dora.PollOnceAsync(CancellationToken.None);

        Assert.True(dora.PeerFileUnreadable);
        Assert.Equal(before, FolderSnapshot.Of(Folder));
        Assert.Equal(calls, relay.Calls);
        Assert.Equal(waiting, await IdsIn(dorasMail));
        Assert.Equal(posted, await IdsIn(alicesMail));
        Assert.Equal(1, dora.Undelivered);

        ContactsFolder.Put(Folder, PeerStore.FileName, valid);
        dora.Start();
        Waits.Until(
            () =>
            {
                net.Clock.Advance(TimeSpan.FromSeconds(1));
                return !dora.PeerFileUnreadable && dora.Inbox.Count == 2 && dora.Undelivered == 0;
            },
            "the service to go on");

        Assert.Null(dora.AddPeer(PeerCard.Format(ContactsFolder.Ann)));
        Assert.Equal(2, dora.Peers.Count);
        Assert.Empty(await IdsIn(dorasMail));
    }

    private static Task<string?> Now(string? result)
    {
        return Task.FromResult(result);
    }

    private static async Task<string[]> IdsIn(RelayClient mailbox)
    {
        return (await mailbox.FetchAsync(CancellationToken.None)).Select(message => message.Id).ToArray();
    }

    private InstanceKeys KeysOf(string name)
    {
        return new KeyStore(Instances.Curve, new FixedRandomSource(99)).LoadOrCreate(net.FolderOf(name));
    }

    private RequestService OpenDora()
    {
        RequestService service = new(net.ServiceOptions("Dora", 4, relay));
        services.Add(service);
        return service;
    }

    private void Swap(string state)
    {
        switch (state)
        {
            case "format 1":
                ContactsFolder.Put(Folder, PeerStore.FileName, ContactsFolder.WithContacts(1));
                break;
            case "format 2":
                ContactsFolder.Put(Folder, PeerStore.FileName, ContactsFolder.WithContacts(2));
                break;
            case "format 4":
                ContactsFolder.Put(Folder, PeerStore.FileName, ContactsFolder.Empty(4));
                break;
            case "missing":
                File.Delete(PeersPath);
                break;
            default:
                ContactsFolder.Put(Folder, PeerStore.FileName, "{\"version\":"u8.ToArray());
                break;
        }
    }

    private static ProposeDraft Draft(string question, string decider)
    {
        ProposeDraft draft = new() { Question = question, Rule = DecisionRule.SingleOwner };
        draft.Options[0].Title = "One";
        draft.Options[1].Title = "Two";
        draft.Deciders.Add(decider);
        return draft;
    }
}
