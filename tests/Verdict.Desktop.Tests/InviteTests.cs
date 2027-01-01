using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Verdict.Core.Identity;
using Verdict.Core.Tests.Identity;
using Verdict.Identity;
using Verdict.Tests.Shared;

namespace Verdict.Desktop.Tests;

/// <summary>Job 743 AC-7 to AC-9: <see cref="VerdictApp.CreateInviteAsync"/> and
/// <see cref="VerdictApp.AcceptInviteAsync"/> against the real relay. Job 749 AC-2 and AC-6: the <c>v2</c> code, the
/// name the invitee needs and the reply that could not be queued (the inviter's side is in
/// <see cref="InviteReplyTests"/>).</summary>
public sealed class InviteTests : IDisposable
{
    private readonly Network net = new();

    public void Dispose()
    {
        net.Dispose();
    }

    // AC-7
    [Fact]
    public async Task Create_UploadsTheOwnCard_AndSetsTheInvite()
    {
        VerdictApp alice = net.Open("Alice", 1);
        int changes = 0;
        alice.Changed += () => Interlocked.Increment(ref changes);

        string? refusal = await alice.CreateInviteAsync();

        Assert.Null(refusal);
        InviteView invite = Assert.IsType<InviteView>(alice.Invite);
        InviteCode code = InviteCode.Parse(invite.Code);
        Assert.Equal(63, invite.Code.Length);
        Assert.Equal(net.Clock.GetUtcNow() + TimeSpan.FromMinutes(60), invite.ExpiresAt);
        Assert.Equal(1, Volatile.Read(ref changes));
        byte[]? stored = await TakeAsync(code.Id);
        Assert.Equal(Encoding.UTF8.GetBytes(alice.OwnCard!), stored);
        Assert.True(code.Matches(stored!));
    }

    // AC-7: nothing is uploaded without a name or a relay.
    [Fact]
    public async Task Create_WithoutANameOrARelay_RefusesAndSendsNothing()
    {
        using Solo solo = new();

        string? noName = await solo.App.CreateInviteAsync();
        Assert.Null(solo.App.SaveSettings("Alice", ""));
        string? noRelay = await solo.App.CreateInviteAsync();

        Assert.Equal("Set your name before you make an invite.", noName);
        Assert.Equal("Set a relay before you use invites.", noRelay);
        Assert.Equal(0, solo.Handler.Calls);
        Assert.Null(solo.App.Invite);
    }

    // AC-7
    [Theory]
    [InlineData(429, "The relay takes no more invites right now.")]
    [InlineData(507, "The relay takes no more invites right now.")]
    [InlineData(404, "The relay does not offer invites.")]
    [InlineData(405, "The relay does not offer invites.")]
    [InlineData(500, "The relay could not be reached.")]
    [InlineData(409, "The relay could not be reached.")]
    public async Task Create_RelayRefuses_FixedTextAndNoInvite(int status, string expected)
    {
        using RelaySwitch relay = new() { Answers = (HttpStatusCode)status };
        VerdictApp alice = net.Open("Alice", 1, relaySwitch: relay);

        string? refusal = await alice.CreateInviteAsync();

        Assert.Equal(expected, refusal);
        Assert.Null(alice.Invite);
    }

    // AC-7
    [Fact]
    public async Task Create_RelayDown_FixedTextAndNoInvite()
    {
        using RelaySwitch relay = new() { Down = true };
        VerdictApp alice = net.Open("Alice", 1, relaySwitch: relay);

        string? refusal = await alice.CreateInviteAsync();

        Assert.Equal("The relay could not be reached.", refusal);
        Assert.Null(alice.Invite);
    }

    // AC-7: the code lives in memory only.
    [Fact]
    public async Task Create_WritesTheCodeToNoFile()
    {
        VerdictApp alice = net.Open("Alice", 1);

        Assert.Null(await alice.CreateInviteAsync());

        InviteCode code = InviteCode.Parse(alice.Invite!.Code);
        string[] files = Directory.GetFiles(net.FolderOf("Alice"), "*", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        foreach (string file in files)
        {
            string text = Encoding.Latin1.GetString(File.ReadAllBytes(file));
            Assert.DoesNotContain(code.Id, text, StringComparison.Ordinal);
            Assert.DoesNotContain(code.Text.Split('.')[1], text, StringComparison.Ordinal);
            Assert.DoesNotContain(code.Text.Split('.')[2], text, StringComparison.Ordinal);
            Assert.DoesNotContain(InviteCode.Prefix, text, StringComparison.Ordinal);
        }
    }

    // AC-7
    [Fact]
    public async Task Invite_IsNullOnceTheClockReachesExpiry()
    {
        VerdictApp alice = net.Open("Alice", 1);
        Assert.Null(await alice.CreateInviteAsync());

        net.Clock.Advance(TimeSpan.FromMinutes(60) - TimeSpan.FromSeconds(1));
        InviteView? before = alice.Invite;
        net.Clock.Advance(TimeSpan.FromSeconds(1));
        InviteView? at = alice.Invite;

        Assert.NotNull(before);
        Assert.Null(at);
    }

    // AC-8
    [Fact]
    public async Task Accept_AddsTheInviterAsVerified_AndTheRelayHoldsNoCard()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(await alice.CreateInviteAsync());
        string code = alice.Invite!.Code;
        int changes = 0;
        bob.Changed += () => Interlocked.Increment(ref changes);

        string? refusal = await bob.AcceptInviteAsync("  " + code + "\n");

        Assert.Null(refusal);
        PeerView peer = Assert.Single(bob.Peers);
        Assert.Equal("Alice", peer.Name);
        Assert.Equal(alice.OwnId, peer.Id);
        Assert.True(peer.Verified);
        Assert.Equal(1, Volatile.Read(ref changes));
        using JsonDocument saved = JsonDocument.Parse(File.ReadAllBytes(PeersFile("Bob")));
        JsonElement stored = Assert.Single(saved.RootElement.GetProperty("peers").EnumerateArray());
        Assert.Equal(alice.OwnCard, stored.GetProperty("card").GetString());
        Assert.Null(await TakeAsync(InviteCode.Parse(code).Id));
        // Job 749: the reply to the inviter waits in the outbox; the inviter gains the invitee when it arrives.
        Assert.Equal(1, bob.Undelivered);
        Assert.Empty(alice.Peers);
        // Job 748 AC-9: the stored value is the fingerprint of both keys of the inviter's card, and a new instance on
        // the folder shows the inviter Verified.
        PublicIdentity card = PeerCard.Parse(alice.OwnCard!);
        Assert.Equal(Fingerprint.Of(card.SigningKey, card.SealingKey), stored.GetProperty("verified").GetString());
        Assert.Equal(alice.OwnFingerprint, stored.GetProperty("verified").GetString());
        VerdictApp reopened = net.Reopen(bob, 2, null);
        Waits.Until(() => reopened.Peers.Count == 1, "Peers has one entry");
        Assert.True(reopened.Peers[0].Verified);
        Assert.Equal(alice.OwnFingerprint, reopened.Peers[0].Fingerprint);
    }

    // Job 749 AC-2: the relay is asked for the derived id, never for the secret part of the code.
    [Fact]
    public async Task CreateAndAccept_PostTheDerivedId_NeverTheSecret()
    {
        using RequestLog aliceLog = new();
        using RequestLog bobLog = new();
        VerdictApp alice = net.Open("Alice", 1, relaySwitch: aliceLog);
        VerdictApp bob = net.Open("Bob", 2, relaySwitch: bobLog);

        Assert.Null(await alice.CreateInviteAsync());
        string code = alice.Invite!.Code;
        Assert.Null(await bob.AcceptInviteAsync(code));

        string secret = code.Split('.')[1];
        string id = InviteCode.Parse(code).Id;
        Assert.NotEqual(secret, id);
        Assert.Equal("/invites/" + id, Assert.Single(aliceLog.Paths, path => path.StartsWith("/invites/")));
        Assert.Equal("/invites/" + id + "/take", Assert.Single(bobLog.Paths, path => path.StartsWith("/invites/")));
        Assert.All(aliceLog.Seen.Concat(bobLog.Seen), seen =>
        {
            Assert.DoesNotContain(secret, seen, StringComparison.Ordinal);
            Assert.DoesNotContain(code.Split('.')[2], seen, StringComparison.Ordinal);
        });
    }

    // Job 749 AC-6: without a name there is no card to send back, so nothing is asked of the relay and the invite
    // stays takeable.
    [Fact]
    public async Task Accept_WithoutAName_RefusesWithoutARequest_AndTheInviteStays()
    {
        using RelaySwitch relay = new();
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.OpenUnnamed("Bob", 2, relay);
        Assert.Null(await alice.CreateInviteAsync());
        string code = alice.Invite!.Code;
        int before = relay.Calls;

        string? refusal = await bob.AcceptInviteAsync(code);

        Assert.Equal("Set your name before you accept an invite.", refusal);
        Assert.Equal(before, relay.Calls);
        Assert.Empty(bob.Peers);
        ContactsFolder.AssertNoContacts(net.FolderOf("Bob"));
        Assert.Null(bob.SaveSettings("Bob", net.RelayUrl.AbsoluteUri));
        Assert.Null(await bob.AcceptInviteAsync(code));
        Assert.True(Assert.Single(bob.Peers).Verified);
    }

    // Job 749 AC-6: the inviter is saved, but the outbox cannot be written (its file is a folder that is not
    // empty): the result says so and the inviter stays a Verified peer, also after a reopen.
    [Fact]
    public async Task Accept_TheReplyCannotBeQueued_SaysSo_AndTheInviterStaysVerified()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(await alice.CreateInviteAsync());
        string outboxFile = Path.Combine(net.FolderOf("Bob"), FileOutboxStore.FileName);
        File.Delete(outboxFile);
        Directory.CreateDirectory(outboxFile);
        File.WriteAllText(Path.Combine(outboxFile, "in-the-way"), "x");

        string? result = await bob.AcceptInviteAsync(alice.Invite!.Code);

        Assert.Equal("The inviter was added, but your card could not be sent back.", result);
        Assert.Equal(RequestService.InviteReplyNotSent, result);
        PeerView peer = Assert.Single(bob.Peers);
        Assert.Equal(alice.OwnId, peer.Id);
        Assert.True(peer.Verified);
        Assert.Equal(0, bob.Undelivered);
        Directory.Delete(outboxFile, recursive: true);
        VerdictApp reopened = net.Reopen(bob, 2, null);
        Assert.True(Assert.Single(reopened.Peers).Verified);
    }

    // AC-8: a peer known with the same keys is marked Verified and keeps its stored name.
    [Fact]
    public async Task Accept_OfAKnownPeer_MarksItVerifiedAndKeepsItsName()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(bob.AddPeer(alice.OwnCard!));
        Assert.Null(alice.SaveSettings("Alicia", net.RelayUrl.AbsoluteUri));
        Assert.Null(await alice.CreateInviteAsync());

        string? refusal = await bob.AcceptInviteAsync(alice.Invite!.Code);

        Assert.Null(refusal);
        PeerView peer = Assert.Single(bob.Peers);
        Assert.Equal("Alice", peer.Name);
        Assert.True(peer.Verified);
    }

    // AC-9: a bad code sends no request.
    [Theory]
    [InlineData("verdict-invite-v2.short.short")]
    [InlineData("verdict-invite-v2.AAAAAAAAAAAAAAAAAAAAAA")]
    // Job 749 AC-2: a v1 code is no longer read.
    [InlineData("verdict-invite-v1.AAAAAAAAAAAAAAAAAAAAAA.AAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("verdict-invite-v3.AAAAAAAAAAAAAAAAAAAAAA.AAAAAAAAAAAAAAAAAAAAAA")]
    public async Task Accept_ABadCode_RefusesWithoutARequest(string code)
    {
        using RelaySwitch relay = new();
        VerdictApp bob = net.Open("Bob", 2, relaySwitch: relay);
        int before = relay.Calls;

        string? refusal = await bob.AcceptInviteAsync(code);

        Assert.Equal("The invite code is not valid.", refusal);
        Assert.Equal(before, relay.Calls);
        Assert.Empty(bob.Peers);
        ContactsFolder.AssertNoContacts(net.FolderOf("Bob"));
    }

    // AC-9
    [Fact]
    public async Task Accept_WithoutARelay_Refuses()
    {
        using Solo solo = new();
        Assert.Null(solo.App.SaveSettings("Bob", ""));

        string? refusal = await solo.App.AcceptInviteAsync(CodeFor("any card"u8.ToArray()).Text);

        Assert.Equal("Set a relay before you use invites.", refusal);
        Assert.Equal(0, solo.Handler.Calls);
    }

    // AC-9: an unknown code, and a code that was used.
    [Fact]
    public async Task Accept_AnUnknownOrUsedCode_IsNotFound()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        VerdictApp carol = net.Open("Carol", 3);
        Assert.Null(await alice.CreateInviteAsync());
        string code = alice.Invite!.Code;
        Assert.Null(await bob.AcceptInviteAsync(code));

        string? used = await carol.AcceptInviteAsync(code);
        string? unknown = await carol.AcceptInviteAsync(CodeFor("any card"u8.ToArray()).Text);

        Assert.Equal("The invite was not found: it is used up or has expired.", used);
        Assert.Equal("The invite was not found: it is used up or has expired.", unknown);
        Assert.Empty(carol.Peers);
        ContactsFolder.AssertNoContacts(net.FolderOf("Carol"));
    }

    // AC-9: the relay's clock has passed the invite's 60 minutes.
    [Fact]
    public async Task Accept_AnExpiredCode_IsNotFound()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(await alice.CreateInviteAsync());
        string code = alice.Invite!.Code;
        net.Clock.Advance(TimeSpan.FromMinutes(60));

        string? refusal = await bob.AcceptInviteAsync(code);

        Assert.Equal("The invite was not found: it is used up or has expired.", refusal);
        Assert.Empty(bob.Peers);
    }

    // AC-9: the relay hands out another card under the code's id: other keys, only another sealing key, only another
    // name, or bytes that are no card.
    [Theory]
    [InlineData("other")]
    [InlineData("sealing")]
    [InlineData("name")]
    [InlineData("garbage")]
    public async Task Accept_ASwappedCard_DoesNotMatchItsCode(string swap)
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        VerdictApp carol = net.Open("Carol", 3);
        PublicIdentity real = PeerCard.Parse(alice.OwnCard!);
        PublicIdentity other = PeerCard.Parse(carol.OwnCard!);
        byte[] planted = swap switch
        {
            "other" => Encoding.UTF8.GetBytes(carol.OwnCard!),
            "sealing" => CardOf("Alice", real.SigningKey, other.SealingKey),
            "name" => CardOf("Alicia", real.SigningKey, real.SealingKey),
            _ => "no card at all"u8.ToArray(),
        };
        InviteCode code = CodeFor(Encoding.UTF8.GetBytes(alice.OwnCard!));
        await PlantAsync(code.Id, planted);

        string? refusal = await bob.AcceptInviteAsync(code.Text);

        Assert.Equal("The invite does not match its code.", refusal);
        Assert.Empty(bob.Peers);
        ContactsFolder.AssertNoContacts(net.FolderOf("Bob"));
    }

    // AC-9: the code matches its bytes, but the bytes are no peer card.
    [Fact]
    public async Task Accept_BytesThatAreNoCard_DoNotMatch()
    {
        VerdictApp bob = net.Open("Bob", 2);
        byte[] bytes = "verdict-peer-v1.not.a.card.x"u8.ToArray();
        InviteCode code = CodeFor(bytes);
        await PlantAsync(code.Id, bytes);

        string? refusal = await bob.AcceptInviteAsync(code.Text);

        Assert.Equal("The invite does not match its code.", refusal);
        Assert.Empty(bob.Peers);
    }

    // AC-9
    [Fact]
    public async Task Accept_TheOwnInvite_GetsTheBookRefusal()
    {
        VerdictApp alice = net.Open("Alice", 1);
        Assert.Null(await alice.CreateInviteAsync());

        string? refusal = await alice.AcceptInviteAsync(alice.Invite!.Code);

        Assert.Equal("A peer cannot use this instance's own key.", refusal);
        Assert.Empty(alice.Peers);
        ContactsFolder.AssertNoContacts(net.FolderOf("Alice"));
    }

    // AC-9: the signing key is known with another sealing key.
    [Fact]
    public async Task Accept_AKnownSigningKeyWithAnotherSealingKey_GetsTheBookRefusal()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        VerdictApp carol = net.Open("Carol", 3);
        PublicIdentity real = PeerCard.Parse(alice.OwnCard!);
        byte[] lookalike = CardOf("Alice", real.SigningKey, PeerCard.Parse(carol.OwnCard!).SealingKey);
        Assert.Null(bob.AddPeer(Encoding.UTF8.GetString(lookalike)));
        byte[] before = File.ReadAllBytes(PeersFile("Bob"));
        Assert.Null(await alice.CreateInviteAsync());

        string? refusal = await bob.AcceptInviteAsync(alice.Invite!.Code);

        Assert.Equal("A peer with this signing key is already added.", refusal);
        Assert.False(Assert.Single(bob.Peers).Verified);
        Assert.Equal(before, File.ReadAllBytes(PeersFile("Bob")));
    }

    // Job 815 AC-5: with the relay down the invite stays on it.
    [Fact]
    public async Task Accept_RelayDown_FixedTextAndTheInviteStays()
    {
        using RelaySwitch relay = new();
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2, relaySwitch: relay);
        Assert.Null(await alice.CreateInviteAsync());
        string code = alice.Invite!.Code;
        relay.Down = true;

        string? refusal = await bob.AcceptInviteAsync(code);

        Assert.Equal("The relay could not be reached.", refusal);
        Assert.Empty(bob.Peers);
        relay.Down = false;
        Assert.Null(await bob.AcceptInviteAsync(code));
        Assert.True(Assert.Single(bob.Peers).Verified);
    }

    // Job 815 AC-5: any other status of the take reads "refused", never "could not be reached"; the invite stays.
    [Theory]
    [InlineData(500)]
    [InlineData(429)]
    public async Task Accept_RelayAnswersAnotherStatus_RefusedText(int status)
    {
        using RelaySwitch relay = new();
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2, relaySwitch: relay);
        Assert.Null(await alice.CreateInviteAsync());
        string code = alice.Invite!.Code;
        relay.Answers = (HttpStatusCode)status;

        string? refusal = await bob.AcceptInviteAsync(code);

        Assert.Equal("The relay refused the invite. Try again later.", refusal);
        Assert.Empty(bob.Peers);
        ContactsFolder.AssertNoContacts(net.FolderOf("Bob"));
        relay.Answers = null;
        Assert.Null(await bob.AcceptInviteAsync(code));
    }

    // Job 815 AC-5: a timeout of the take reads "could not be reached".
    [Fact]
    public async Task Accept_TakeTimesOut_UnreachableText()
    {
        using RelaySwitch relay = new();
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2, relaySwitch: relay);
        Assert.Null(await alice.CreateInviteAsync());
        relay.Timeout = true;

        string? refusal = await bob.AcceptInviteAsync(alice.Invite!.Code);

        Assert.Equal("The relay could not be reached.", refusal);
        Assert.Empty(bob.Peers);
    }

    // Job 815 AC-6: the three take refusals in German.
    [Fact]
    public async Task Accept_Refusals_InGerman()
    {
        using RelaySwitch relay = new();
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2, relaySwitch: relay);
        Assert.Null(bob.SetLanguage("de"));
        Assert.Null(await alice.CreateInviteAsync());
        string code = alice.Invite!.Code;
        Texts german = bob.Texts;

        relay.Answers = HttpStatusCode.TooManyRequests;
        Assert.Equal(
            "Das Relay hat die Einladung abgelehnt. Bitte versuchen Sie es später erneut.",
            german.Fixed(await bob.AcceptInviteAsync(code)));
        relay.Answers = null;
        relay.Down = true;
        Assert.Equal(
            "Das Relay war nicht erreichbar.",
            german.Fixed(await bob.AcceptInviteAsync(code)));
        relay.Down = false;
        relay.Answers = HttpStatusCode.NotFound;
        Assert.Equal(
            "Die Einladung wurde nicht gefunden: Sie ist verbraucht oder abgelaufen.",
            german.Fixed(await bob.AcceptInviteAsync(code)));
    }

    // A failed save gives the fixed text; the book and peers.json stay as they were.
    [Fact]
    public async Task Accept_SaveFails_FixedTextAndTheBookIsReloaded()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2, peerStore: net.ImpatientPeers("Bob"));
        VerdictApp carol = net.Open("Carol", 3);
        Assert.Null(bob.AddPeer(carol.OwnCard!));
        byte[] before = File.ReadAllBytes(PeersFile("Bob"));
        Assert.Null(await alice.CreateInviteAsync());
        int changes = 0;
        bob.Changed += () => Interlocked.Increment(ref changes);

        // The save fails as on develop since job 745: another holder of the identity lock, and a store that does
        // not wait for it.
        string? refusal;
        using (net.HoldLock("Bob"))
        {
            refusal = await bob.AcceptInviteAsync(alice.Invite!.Code);
        }

        Assert.Equal("The data folder is in use by another program.", refusal);
        PeerView peer = Assert.Single(bob.Peers);
        Assert.Equal("Carol", peer.Name);
        Assert.False(peer.Verified);
        Assert.Equal(before, File.ReadAllBytes(PeersFile("Bob")));
        Assert.Equal(0, Volatile.Read(ref changes));
    }

    // Job 824 AC-1, AC-4: the code the invitee parsed is cleared once the accept returns, on success too.
    [Fact]
    public async Task Accept_Succeeds_TheParsedCodeIsCleared()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(await alice.CreateInviteAsync());
        List<InviteCode> parsed = Collect(bob);

        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));

        InviteCode code = Assert.Single(parsed);
        Assert.Equal(InviteCode.Parse(alice.Invite!.Code).Id, code.Id);
        Assert.True(code.IsCleared);
    }

    // Job 824 AC-4: a used code (404 on the take) is cleared too.
    [Fact]
    public async Task Accept_NotFound_TheParsedCodeIsCleared()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        VerdictApp carol = net.Open("Carol", 3);
        Assert.Null(await alice.CreateInviteAsync());
        string code = alice.Invite!.Code;
        Assert.Null(await bob.AcceptInviteAsync(code));
        List<InviteCode> parsed = Collect(carol);

        Assert.Equal(RequestService.InviteNotFound, await carol.AcceptInviteAsync(code));

        Assert.True(Assert.Single(parsed).IsCleared);
    }

    // Job 824 AC-4: a swapped card that fails Matches.
    [Fact]
    public async Task Accept_Mismatch_TheParsedCodeIsCleared()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        VerdictApp carol = net.Open("Carol", 3);
        InviteCode code = CodeFor(Encoding.UTF8.GetBytes(alice.OwnCard!));
        await PlantAsync(code.Id, Encoding.UTF8.GetBytes(carol.OwnCard!));
        List<InviteCode> parsed = Collect(bob);

        Assert.Equal(RequestService.InviteMismatch, await bob.AcceptInviteAsync(code.Text));

        Assert.True(Assert.Single(parsed).IsCleared);
    }

    // Job 824 AC-4: the relay stopped.
    [Fact]
    public async Task Accept_RelayUnreachable_TheParsedCodeIsCleared()
    {
        using RelaySwitch relay = new();
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2, relaySwitch: relay);
        Assert.Null(await alice.CreateInviteAsync());
        relay.Down = true;
        List<InviteCode> parsed = Collect(bob);

        Assert.Equal(RequestService.RelayUnreachable, await bob.AcceptInviteAsync(alice.Invite!.Code));

        Assert.True(Assert.Single(parsed).IsCleared);
    }

    // Job 824 AC-4: the inviter's own code gets the book refusal; the parsed copy is cleared, the open invite is not.
    [Fact]
    public async Task Accept_TheOwnInvite_TheParsedCodeIsCleared_TheOpenOneIsNot()
    {
        VerdictApp alice = net.Open("Alice", 1);
        List<InviteCode> codes = Collect(alice);
        Assert.Null(await alice.CreateInviteAsync());

        Assert.Equal("A peer cannot use this instance's own key.", await alice.AcceptInviteAsync(alice.Invite!.Code));

        Assert.Equal(2, codes.Count);
        Assert.False(codes[0].IsCleared);
        Assert.True(codes[1].IsCleared);
    }

    // Job 824 AC-4: the reply could not be queued.
    [Fact]
    public async Task Accept_ReplyNotSent_TheParsedCodeIsCleared()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(await alice.CreateInviteAsync());
        string outboxFile = Path.Combine(net.FolderOf("Bob"), FileOutboxStore.FileName);
        File.Delete(outboxFile);
        Directory.CreateDirectory(outboxFile);
        File.WriteAllText(Path.Combine(outboxFile, "in-the-way"), "x");
        List<InviteCode> parsed = Collect(bob);

        Assert.Equal(RequestService.InviteReplyNotSent, await bob.AcceptInviteAsync(alice.Invite!.Code));

        Assert.True(Assert.Single(parsed).IsCleared);
        Directory.Delete(outboxFile, recursive: true);
    }

    // Job 824 AC-4: a code that fails Parse reaches no seam.
    [Fact]
    public async Task Accept_ABadCode_ReachesNoSeam()
    {
        VerdictApp bob = net.Open("Bob", 2);
        List<InviteCode> parsed = Collect(bob);

        Assert.Equal("The invite code is not valid.", await bob.AcceptInviteAsync("verdict-invite-v2.short.short"));

        Assert.Empty(parsed);
    }

    /// <summary>Every code <paramref name="app"/> makes or parses (job 824's seam), in order.</summary>
    private static List<InviteCode> Collect(VerdictApp app)
    {
        List<InviteCode> codes = [];
        app.Service.InviteCodeMade = codes.Add;
        return codes;
    }

    private string PeersFile(string name)
    {
        return Path.Combine(net.FolderOf(name), PeerStore.FileName);
    }

    private static InviteCode CodeFor(byte[] card)
    {
        return InviteCode.Create(new FixedRandomSource(77), card);
    }

    private static byte[] CardOf(string name, byte[] signingKey, byte[] sealingKey)
    {
        return Encoding.UTF8.GetBytes(PeerCard.Format(new PublicIdentity(name, signingKey, sealingKey)));
    }

    /// <summary>Posts a card straight to the relay under an invite id (what a relay that swaps cards would hand
    /// out).</summary>
    private async Task PlantAsync(string id, byte[] card)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "/invites/" + id);
        request.Content = new ByteArrayContent(card);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using HttpResponseMessage response = await net.RelayHttp().SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    /// <summary>Takes an invite straight from the relay; null when it holds none.</summary>
    private async Task<byte[]?> TakeAsync(string id)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "/invites/" + id + "/take");
        using HttpResponseMessage response = await net.RelayHttp().SendAsync(request);
        return response.StatusCode == HttpStatusCode.OK ? await response.Content.ReadAsByteArrayAsync() : null;
    }

    /// <summary>Records the path and the whole URL of every request an instance sends, then lets it through.</summary>
    private sealed class RequestLog : RelaySwitch
    {
        private readonly List<string> paths = [];
        private readonly List<string> seen = [];
        private readonly Lock gate = new();

        public IReadOnlyList<string> Paths
        {
            get
            {
                lock (gate)
                {
                    return paths.ToList();
                }
            }
        }

        public IReadOnlyList<string> Seen
        {
            get
            {
                lock (gate)
                {
                    return seen.ToList();
                }
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            lock (gate)
            {
                paths.Add(request.RequestUri!.AbsolutePath);
                seen.Add(request.RequestUri.AbsoluteUri + "\n" + request.Headers);
            }

            return base.SendAsync(request, cancel);
        }
    }
}
