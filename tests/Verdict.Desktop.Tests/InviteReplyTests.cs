using System.Text;
using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Core.Messages;
using Verdict.Core.Relay;
using Verdict.Core.Tests.Identity;
using Verdict.Identity;
using Verdict.Tests.Shared;

namespace Verdict.Desktop.Tests;

/// <summary>Job 749 AC-5 and AC-7 to AC-11: the invitee's <c>invite-reply</c> makes the inviter gain the invitee,
/// and every reply that does not prove an open invite is dropped with the peer book unchanged. All on the real
/// relay; delivery is driven by awaited polls, forged replies are sealed here with other keys and posted
/// straight to the relay.</summary>
public sealed class InviteReplyTests : IDisposable
{
    private const string NoMatch = "The invite reply matches no open invite.";
    private const string Invalid = "The invite reply payload is not valid.";
    private const string UnknownKey = "The message is signed by an unknown key.";

    private readonly Network net = new();
    private readonly InstanceKeys stranger = Instances.Keys(77);

    public void Dispose()
    {
        net.Dispose();
    }

    // AC-5
    [Fact]
    public async Task Reply_MakesBothVerifiedPeers_AndRequestAndVerdictFlow()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(await alice.CreateInviteAsync());

        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));
        await Network.PollAsync(bob, alice);

        PeerView inviter = Assert.Single(bob.Peers);
        Assert.Equal(alice.OwnId, inviter.Id);
        Assert.True(inviter.Verified);
        PeerView invitee = Assert.Single(alice.Peers);
        Assert.Equal("Bob", invitee.Name);
        Assert.Equal(bob.OwnId, invitee.Id);
        Assert.True(invitee.Verified);
        // Both keys: the stored card is the invitee's own card.
        Assert.Contains(bob.OwnCard!, File.ReadAllText(PeersFile("Alice")), StringComparison.Ordinal);
        Assert.Equal(0, alice.RefusedCount);
        Assert.Equal("Bob", alice.InviteAcceptedBy);
        Assert.Null(alice.InviteAcceptedWarning);
        Assert.Null(alice.Invite);
        Assert.Equal(0, bob.Undelivered);
        Assert.Empty(await net.ClientFor(KeysOf("Alice")).FetchAsync(CancellationToken.None));

        // A new app on A's folder still shows B Verified.
        alice = net.Reopen(alice, 1, null);
        PeerView kept = Assert.Single(alice.Peers);
        Assert.Equal(bob.OwnId, kept.Id);
        Assert.True(kept.Verified);

        // A request from A to B and B's verdict back are both taken.
        ProposeDraft draft = new() { Question = "Which database?" };
        draft.Options[0].Title = "SQLite";
        draft.Options[1].Title = "Postgres";
        draft.Deciders.Add(bob.OwnId);
        (string? key, string? error) = alice.Send(draft);
        Assert.Null(error);
        await Network.PollAsync(alice, bob);
        Assert.Equal("Which database?", Assert.Single(bob.Inbox).Question);
        Assert.Null(bob.GiveVerdict(key!, bob.Find(key!)!.Options[1].Id, null));
        await Network.PollAsync(bob, alice);
        Assert.Equal(RequestStatus.Decided, alice.Find(key!)!.Status);
        Assert.Equal("Postgres", alice.Find(key!)!.DecidedTitle);
        Assert.Equal(0, alice.RefusedCount);
        Assert.Equal(0, bob.RefusedCount);
    }

    // AC-7: a proof made with another code; the right reply is still taken afterwards.
    [Fact]
    public async Task Reply_WithTheProofOfAnotherCode_IsDropped_AndDoesNotUseUpTheInvite()
    {
        (VerdictApp alice, VerdictApp bob) = await InviterWithAPeerAsync();
        Assert.Null(await alice.CreateInviteAsync());
        string code = alice.Invite!.Code;
        InviteCode other = InviteCode.Create(new FixedRandomSource(77), Encoding.UTF8.GetBytes(alice.OwnCard!));
        await PostReplyAsync(stranger, "Alice", ReplyOf(stranger, "Mallory", other));

        await ExpectDroppedAsync(alice, NoMatch);

        Assert.Equal(code, alice.Invite!.Code);
        Assert.Null(await bob.AcceptInviteAsync(code));
        await Network.PollAsync(bob, alice);
        Assert.True(alice.Peers.Single(peer => peer.Id == bob.OwnId).Verified);
        Assert.Equal(2, alice.Peers.Count);
    }

    // AC-7: A's clock reached the invite's expiry before the reply came (another invite is still open).
    [Fact]
    public async Task Reply_AfterTheInvitesExpiry_IsDropped()
    {
        (VerdictApp alice, VerdictApp bob) = await InviterWithAPeerAsync();
        Assert.Null(await alice.CreateInviteAsync());
        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));
        net.Clock.Advance(TimeSpan.FromMinutes(30));
        Assert.Null(await alice.CreateInviteAsync());
        net.Clock.Advance(TimeSpan.FromMinutes(30));
        await bob.PollOnceAsync(CancellationToken.None);

        await ExpectDroppedAsync(alice, NoMatch);

        Assert.NotNull(alice.Invite);
    }

    // AC-7: one second before the expiry the reply is still taken.
    [Fact]
    public async Task Reply_JustBeforeTheInvitesExpiry_IsTaken()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(await alice.CreateInviteAsync());
        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));
        net.Clock.Advance(TimeSpan.FromMinutes(60) - TimeSpan.FromSeconds(1));

        await Network.PollAsync(bob, alice);

        Assert.True(Assert.Single(alice.Peers).Verified);
    }

    // AC-7: A was restarted (the codes live in memory only) and has made a new invite since.
    [Fact]
    public async Task Reply_AfterARestart_IsDropped()
    {
        (VerdictApp alice, VerdictApp bob) = await InviterWithAPeerAsync();
        Assert.Null(await alice.CreateInviteAsync());
        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));
        alice = net.Reopen(alice, 11, null);
        Assert.Null(alice.Invite);
        Assert.Null(await alice.CreateInviteAsync());
        await bob.PollOnceAsync(CancellationToken.None);

        await ExpectDroppedAsync(alice, NoMatch);
    }

    // AC-7, AC-9: each invite takes one reply. A second sender who holds the same code is dropped (another invite
    // is still open).
    [Fact]
    public async Task Reply_ToAnInviteAlreadyUsed_IsDropped()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(await alice.CreateInviteAsync());
        string code = alice.Invite!.Code;
        Assert.Null(await alice.CreateInviteAsync());
        Assert.Null(await bob.AcceptInviteAsync(code));
        await Network.PollAsync(bob, alice);
        Assert.Single(alice.Peers);
        await PostReplyAsync(stranger, "Alice", ReplyOf(stranger, "Mallory", InviteCode.Parse(code)));

        await ExpectDroppedAsync(alice, NoMatch);

        Assert.Equal(bob.OwnId, Assert.Single(alice.Peers).Id);
    }

    // AC-7: a malformed payload, a card that does not parse, and a card whose signing key is not the sender's. The
    // proof is the right one for the open code each time. The right reply is still taken afterwards.
    [Theory]
    [InlineData("malformed")]
    [InlineData("extra")]
    [InlineData("no-card")]
    [InlineData("other-key")]
    public async Task Reply_WithABadPayload_IsDropped_AndDoesNotUseUpTheInvite(string what)
    {
        (VerdictApp alice, VerdictApp bob) = await InviterWithAPeerAsync();
        Assert.Null(await alice.CreateInviteAsync());
        InviteCode code = InviteCode.Parse(alice.Invite!.Code);
        // A card that names Bob's keys, sent and signed by the stranger.
        string bobCard = bob.OwnCard!;
        byte[] payload = what switch
        {
            "malformed" => "{}"u8.ToArray(),
            "extra" => Encoding.UTF8.GetBytes(
                Encoding.UTF8.GetString(ReplyOf(stranger, "Mallory", code)).Replace("}", ",\"name\":\"M\"}")),
            "no-card" => InviteReplyMessages.Payload("no card", code.ReplyProof("no card"u8.ToArray())),
            _ => InviteReplyMessages.Payload(bobCard, code.ReplyProof(Encoding.UTF8.GetBytes(bobCard))),
        };
        await PostReplyAsync(stranger, "Alice", payload);

        await ExpectDroppedAsync(alice, Invalid);

        Assert.Equal(code.Text, alice.Invite!.Code);
        Assert.Null(await bob.AcceptInviteAsync(code.Text));
        await Network.PollAsync(bob, alice);
        Assert.True(alice.Peers.Single(peer => peer.Id == bob.OwnId).Verified);
    }

    // AC-8: any other kind from an unknown sender is dropped as before, also while an invite is open.
    [Fact]
    public async Task UnknownSender_OfAnotherKind_IsDroppedAsBefore()
    {
        (VerdictApp alice, _) = await InviterWithAPeerAsync();
        Assert.Null(await alice.CreateInviteAsync());
        InviteCode code = InviteCode.Parse(alice.Invite!.Code);
        await PostAsync(stranger, "Alice", CommentMessages.Kind, ReplyOf(stranger, "Mallory", code));

        await ExpectDroppedAsync(alice, UnknownKey);

        await PostAsync(stranger, "Alice", "invite-reply-2", ReplyOf(stranger, "Mallory", code));
        await ExpectDroppedAsync(alice, UnknownKey);
        Assert.NotNull(alice.Invite);
    }

    // AC-8: a reply whose signature is not by the key it names is no reply at all.
    [Fact]
    public async Task UnknownSender_WithAWrongSignature_IsDroppedAsBefore()
    {
        (VerdictApp alice, _) = await InviterWithAPeerAsync();
        Assert.Null(await alice.CreateInviteAsync());
        InviteCode code = InviteCode.Parse(alice.Invite!.Code);
        InstanceKeys victim = Instances.Keys(78);
        byte[] blob = Instances.Envelope.Seal(
            new LyingKeys(victim, stranger), KeysOf("Alice").Identity("Alice"), InviteReplyMessages.Kind,
            ReplyOf(victim, "Victim", code), new FixedRandomSource(41));
        await PostBlobAsync(stranger, "Alice", blob);

        await ExpectDroppedAsync(alice, UnknownKey);

        Assert.NotNull(alice.Invite);
    }

    // AC-8: without an open invite (none made; the only one expired; the only one used; made before a restart) an
    // invite-reply from an unknown sender is dropped as any blob of an unknown sender.
    [Theory]
    [InlineData("none")]
    [InlineData("expired")]
    [InlineData("used")]
    [InlineData("restarted")]
    public async Task Reply_WhileNoInviteIsOpen_IsDroppedAsAnUnknownKey(string why)
    {
        (VerdictApp alice, VerdictApp bob) = await InviterWithAPeerAsync();
        InviteCode code = InviteCode.Create(new FixedRandomSource(77), Encoding.UTF8.GetBytes(alice.OwnCard!));
        if (why != "none")
        {
            Assert.Null(await alice.CreateInviteAsync());
            code = InviteCode.Parse(alice.Invite!.Code);
        }

        switch (why)
        {
            case "expired":
                net.Clock.Advance(TimeSpan.FromMinutes(60));
                break;
            case "used":
                Assert.Null(await bob.AcceptInviteAsync(code.Text));
                await Network.PollAsync(bob, alice);
                Assert.Equal(2, alice.Peers.Count);
                break;
            case "restarted":
                alice = net.Reopen(alice, 11, null);
                break;
            default:
                break;
        }

        await PostReplyAsync(stranger, "Alice", ReplyOf(stranger, "Mallory", code));

        await ExpectDroppedAsync(alice, UnknownKey);
    }

    // AC-9: an earlier invite stays open when a newer one is made; each takes its one reply.
    [Fact]
    public async Task TwoInvites_BothRepliesAreTaken()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        VerdictApp carol = net.Open("Carol", 3);
        Assert.Null(await alice.CreateInviteAsync());
        string first = alice.Invite!.Code;
        Assert.Null(await alice.CreateInviteAsync());
        string second = alice.Invite!.Code;
        Assert.NotEqual(first, second);

        Assert.Null(await bob.AcceptInviteAsync(first));
        await Network.PollAsync(bob, alice);

        Assert.Equal(bob.OwnId, Assert.Single(alice.Peers).Id);
        // The shown invite is the second one, which is still open.
        Assert.Equal(second, alice.Invite!.Code);
        Assert.Null(await carol.AcceptInviteAsync(second));
        await Network.PollAsync(carol, alice);
        Assert.Equal([bob.OwnId, carol.OwnId], alice.Peers.Select(peer => peer.Id));
        Assert.All(alice.Peers, peer => Assert.True(peer.Verified));
        Assert.Null(alice.Invite);
        Assert.Equal("Carol", alice.InviteAcceptedBy);
        Assert.Equal(0, alice.RefusedCount);
    }

    // AC-9: 16 invites are held; the 17th drops the oldest.
    [Fact]
    public async Task SeventeenInvites_TheOldestIsDropped_TheSecondIsStillOpen()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        VerdictApp carol = net.Open("Carol", 3);
        List<string> codes = [];
        for (int i = 0; i < RequestService.MaxOpenInvites + 1; i++)
        {
            Assert.Null(await alice.CreateInviteAsync());
            codes.Add(alice.Invite!.Code);
        }

        Assert.Equal(17, codes.Distinct(StringComparer.Ordinal).Count());
        Assert.Null(await bob.AcceptInviteAsync(codes[0]));
        await bob.PollOnceAsync(CancellationToken.None);
        await ExpectDroppedAsync(alice, NoMatch);

        Assert.Null(await carol.AcceptInviteAsync(codes[1]));
        await Network.PollAsync(carol, alice);
        Assert.Equal(carol.OwnId, Assert.Single(alice.Peers).Id);
    }

    // AC-9: no file of A's data folder ever holds the code, its secret, its check or its id: not after the invite
    // was made, and not after its reply was taken.
    [Fact]
    public async Task TheCodeAndItsSecret_AreInNoFileOfTheInviter()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(await alice.CreateInviteAsync());
        string first = alice.Invite!.Code;
        Assert.Null(await alice.CreateInviteAsync());
        string second = alice.Invite!.Code;
        AssertInNoFile("Alice", first, second);

        Assert.Null(await bob.AcceptInviteAsync(first));
        await Network.PollAsync(bob, alice);

        Assert.Single(alice.Peers);
        AssertInNoFile("Alice", first, second);
        alice.Dispose();
        AssertInNoFile("Alice", first, second);
    }

    // AC-10: the sender is already a peer with the same keys: it is marked Verified and keeps its stored name.
    [Fact]
    public async Task Reply_FromAKnownPeer_MarksItVerifiedAndKeepsItsName()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        Assert.False(Assert.Single(alice.Peers).Verified);
        Assert.Null(bob.SaveSettings("Bobby", net.RelayUrl.AbsoluteUri));
        Assert.Null(await alice.CreateInviteAsync());

        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));
        await Network.PollAsync(bob, alice);

        PeerView peer = Assert.Single(alice.Peers);
        Assert.Equal("Bob", peer.Name);
        Assert.True(peer.Verified);
        Assert.Equal("Bob", alice.InviteAcceptedBy);
        Assert.Null(alice.InviteAcceptedWarning);
        Assert.Null(alice.Invite);
        Assert.Equal(0, alice.RefusedCount);
    }

    // AC-14 (round 3): the sender is already a peer, kept Unverified, and its stored name reads as another peer's
    // name or as the own one: the reply does not mark it Verified, the line says so, and the invite is used.
    [Theory]
    [InlineData("Bob\nDoe", "Bob Doe", false)]
    [InlineData("Bob  Doe", "Bob Doe", false)]
    [InlineData("Bob Doe", "Bob Doe", false)]
    [InlineData("Alice\u00A0Doe", "Alice Doe", true)]
    [InlineData("Bo\u2063b Doe", "Bob Doe", false)]
    [InlineData("Zoe\u0308 Doe", "Zo\u00EB Doe", false)]
    [InlineData("Alice\uFE0F Doe", "Alice Doe", true)]
    // Job 825: the Mongolian free variation selectors, U+2800 and the reserved default-ignorables (U+E0001 is Cf
    // already, a control row).
    [InlineData("Bo\u180Bb Doe", "Bob Doe", false)]
    [InlineData("Bo\u180Cb Doe", "Bob Doe", false)]
    [InlineData("Bo\u180Db Doe", "Bob Doe", false)]
    [InlineData("Bo\u180Fb Doe", "Bob Doe", false)]
    [InlineData("Bo\u2800b Doe", "Bob Doe", false)]
    [InlineData("Bo\u2065b Doe", "Bob Doe", false)]
    [InlineData("Bo\uFFF0b Doe", "Bob Doe", false)]
    [InlineData("Bo\uFFF8b Doe", "Bob Doe", false)]
    [InlineData("Bo\U000E0001b Doe", "Bob Doe", false)]
    [InlineData("Bo\U000E0080b Doe", "Bob Doe", false)]
    [InlineData("Bo\U000E00FFb Doe", "Bob Doe", false)]
    [InlineData("Bo\U000E01F0b Doe", "Bob Doe", false)]
    [InlineData("Bo\U000E0FFFb Doe", "Bob Doe", false)]
    [InlineData("Alice\u2800 Doe", "Alice Doe", true)]
    // Job 985: U+2800, U+3164 and U+FFA0 read both ways, dropped and as a space: in place of a space and inside a
    // word, against another peer's name and the own name. U+115F stays dropped only.
    [InlineData("Bob\u2800Doe", "Bob Doe", false)]
    [InlineData("Bob\u3164Doe", "Bob Doe", false)]
    [InlineData("Bob\uFFA0Doe", "Bob Doe", false)]
    [InlineData("Bob\u2800Doe", "Bob Doe", true)]
    [InlineData("Bob\u3164Doe", "Bob Doe", true)]
    [InlineData("Bob\uFFA0Doe", "Bob Doe", true)]
    [InlineData("Bo\u3164b Doe", "Bob Doe", false)]
    [InlineData("Bo\uFFA0b Doe", "Bob Doe", false)]
    [InlineData("Bo\u2800b Doe", "Bob Doe", true)]
    [InlineData("Bo\u3164b Doe", "Bob Doe", true)]
    [InlineData("Bo\uFFA0b Doe", "Bob Doe", true)]
    [InlineData("Bo\u115Fb Doe", "Bob Doe", false)]
    [InlineData("Bo\u1160b Doe", "Bob Doe", false)]
    public async Task Reply_FromAKnownPeerWhoseNameReadsAsAnother_StaysUnverified(string name, string taken, bool own)
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Mallory", 2);
        VerdictApp carol = net.Open("Carol", 3);
        Assert.Null((own ? alice : carol).SaveSettings(taken, net.RelayUrl.AbsoluteUri));
        Assert.Null(bob.SaveSettings(name, net.RelayUrl.AbsoluteUri));
        Assert.Null(alice.AddPeer(carol.OwnCard!));
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        Assert.Null(alice.MarkVerified(carol.OwnId));
        bool carolVerified = alice.Peers[0].Verified;
        Assert.Null(await alice.CreateInviteAsync());

        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));
        await Network.PollAsync(bob, alice);

        Assert.Equal([carol.OwnId, bob.OwnId], alice.Peers.Select(peer => peer.Id));
        Assert.False(alice.Peers[1].Verified);
        Assert.Equal(carolVerified, alice.Peers[0].Verified);
        Assert.Equal(name, alice.InviteAcceptedBy);
        Assert.Equal(RequestService.InviteAcceptedUnverified, alice.InviteAcceptedWarning);
        Assert.Equal(0, alice.RefusedCount);
        Assert.Null(alice.Invite);
        // The stored flag, too: a new instance on the folder reads the same (the harness finds the folder by the
        // name the instance was opened with, so not after the own name changed).
        if (!own)
        {
            VerdictApp reopened = net.Reopen(alice, 1, null);
            Waits.Until(() => reopened.Peers.Count == 2, "Peers has two entries");
            Assert.False(reopened.Peers[1].Verified);
        }
    }

    // Job 825 AC-4: the name normaliser throws for the sender's name, the own name or a third peer's name: that
    // name has no key, so the reply from a new sender whose name reads as no other is still taken, but the sender
    // is added Unverified, the line says so, the invite is used and nothing is refused or thrown.
    [Theory]
    [InlineData("Bob")]
    [InlineData("Alice")]
    [InlineData("Carol")]
    public async Task Reply_WhenANameHasNoKey_StaysUnverified(string throwsFor)
    {
        VerdictApp alice = net.Open("Alice", 1, nameNormalizer: input => ThrowFor(input, throwsFor));
        VerdictApp bob = net.Open("Bob", 2);
        VerdictApp carol = net.Open("Carol", 3);
        Assert.Null(alice.AddPeer(carol.OwnCard!));
        Assert.Null(await alice.CreateInviteAsync());

        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));
        await Network.PollAsync(bob, alice);

        Waits.Until(() => alice.Peers.Count == 2, "Peers has two entries");
        Assert.Equal([carol.OwnId, bob.OwnId], alice.Peers.Select(peer => peer.Id));
        Assert.False(alice.Peers[1].Verified);
        Assert.Equal("Bob", alice.InviteAcceptedBy);
        Assert.Equal(RequestService.InviteAcceptedUnverified, alice.InviteAcceptedWarning);
        Assert.Null(alice.Invite);
        Assert.Equal(0, alice.RefusedCount);
    }

    // Job 985 AC-5: a name with U+2800 has two readings, "Bob Doe" (as a space) and "BobDoe" (dropped); when the
    // normaliser throws for either of them, the name has no key and the sender is added Unverified, no throw.
    [Theory]
    [InlineData("Bob Doe")]
    [InlineData("BobDoe")]
    public async Task Reply_WhenOneReadingOfAFillerNameHasNoKey_StaysUnverified(string throwsFor)
    {
        VerdictApp alice = net.Open("Alice", 1, nameNormalizer: input => ThrowFor(input, throwsFor));
        VerdictApp bob = net.Open("Mallory", 2);
        VerdictApp carol = net.Open("Carol", 3);
        Assert.Null(bob.SaveSettings("Bob\u2800Doe", net.RelayUrl.AbsoluteUri));
        Assert.Null(alice.AddPeer(carol.OwnCard!));
        Assert.Null(await alice.CreateInviteAsync());

        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));
        await Network.PollAsync(bob, alice);

        Waits.Until(() => alice.Peers.Count == 2, "Peers has two entries");
        Assert.Equal([carol.OwnId, bob.OwnId], alice.Peers.Select(peer => peer.Id));
        Assert.False(alice.Peers[1].Verified);
        Assert.Equal("Bob\u2800Doe", alice.InviteAcceptedBy);
        Assert.Equal(RequestService.InviteAcceptedUnverified, alice.InviteAcceptedWarning);
        Assert.Null(alice.Invite);
        Assert.Equal(0, alice.RefusedCount);
    }

    // Job 985 AC-3 and AC-6: U+115F and U+1160 are only dropped, so "Bob", U+1160, "Doe" reads as "BobDoe" and not
    // as the known "Bob Doe"; and a filler name that reads as no other name in either reading ("BobDave", "Bob
    // Dave") is marked Verified as usual.
    [Theory]
    [InlineData("Bob\u1160Doe")]
    [InlineData("Bob\u115FDoe")]
    [InlineData("Bob\u2800Dave")]
    public async Task Reply_UnderANameThatReadsAsNoOther_IsMarkedVerified(string name)
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Mallory", 2);
        VerdictApp carol = net.Open("Carol", 3);
        Assert.Null(carol.SaveSettings("Bob Doe", net.RelayUrl.AbsoluteUri));
        Assert.Null(bob.SaveSettings(name, net.RelayUrl.AbsoluteUri));
        Assert.Null(alice.AddPeer(carol.OwnCard!));
        Assert.Null(alice.MarkVerified(carol.OwnId));
        Assert.Null(await alice.CreateInviteAsync());

        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));
        await Network.PollAsync(bob, alice);

        Waits.Until(() => alice.Peers.Count == 2, "Peers has two entries");
        Assert.Equal([carol.OwnId, bob.OwnId], alice.Peers.Select(peer => peer.Id));
        Assert.True(alice.Peers[0].Verified);
        Assert.Equal(name, alice.Peers[1].Name);
        Assert.True(alice.Peers[1].Verified);
        Assert.Equal(name, alice.InviteAcceptedBy);
        Assert.Null(alice.InviteAcceptedWarning);
        Assert.Null(alice.Invite);
        Assert.Equal(0, alice.RefusedCount);
    }

    // Job 825 AC-4, the control: the same setup with the default normaliser marks the sender Verified.
    [Fact]
    public async Task Reply_WithTheDefaultNormalizer_MarksTheSenderVerified()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        VerdictApp carol = net.Open("Carol", 3);
        Assert.Null(alice.AddPeer(carol.OwnCard!));
        Assert.Null(await alice.CreateInviteAsync());

        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));
        await Network.PollAsync(bob, alice);

        Waits.Until(() => alice.Peers.Count == 2, "Peers has two entries");
        Assert.Equal([carol.OwnId, bob.OwnId], alice.Peers.Select(peer => peer.Id));
        Assert.True(alice.Peers[1].Verified);
        Assert.Equal("Bob", alice.InviteAcceptedBy);
        Assert.Null(alice.InviteAcceptedWarning);
        Assert.Null(alice.Invite);
        Assert.Equal(0, alice.RefusedCount);
    }

    /// <summary>A name normaliser that throws <see cref="ArgumentException"/>, as <see cref="string.Normalize()"/>
    /// can, for every input that contains <paramref name="name"/>, and otherwise normalises to NFKC.</summary>
    private static string ThrowFor(string input, string name)
    {
        if (input.Contains(name, StringComparison.Ordinal))
        {
            throw new ArgumentException("The name cannot be normalised.", nameof(input));
        }

        return input.Normalize(NormalizationForm.FormKC);
    }

    // AC-14 (round 3): a known peer the user verified by hand keeps its flag, and no line claims otherwise.
    [Fact]
    public async Task Reply_FromAVerifiedPeerWhoseNameReadsAsAnother_KeepsItsFlagWithoutALine()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Mallory", 2);
        VerdictApp carol = net.Open("Carol", 3);
        Assert.Null(carol.SaveSettings("Bob Doe", net.RelayUrl.AbsoluteUri));
        Assert.Null(bob.SaveSettings("Bob  Doe", net.RelayUrl.AbsoluteUri));
        Assert.Null(alice.AddPeer(carol.OwnCard!));
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        Assert.Null(alice.MarkVerified(bob.OwnId));
        Assert.Null(await alice.CreateInviteAsync());

        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));
        await Network.PollAsync(bob, alice);

        Assert.True(alice.Peers[1].Verified);
        Assert.False(alice.Peers[0].Verified);
        Assert.Equal("Bob  Doe", alice.InviteAcceptedBy);
        Assert.Null(alice.InviteAcceptedWarning);
        Assert.Null(alice.Invite);
    }

    // AC-10 (and the spec review's nit 2): a known peer's reply needs the proof of an open invite as well; without
    // one it changes nothing.
    [Fact]
    public async Task Reply_FromAKnownPeer_WithoutAnOpenInvite_IsDropped()
    {
        (VerdictApp alice, _) = await InviterWithAPeerAsync();
        InstanceKeys carol = KeysOf("Carol");
        InviteCode code = InviteCode.Create(new FixedRandomSource(77), Encoding.UTF8.GetBytes(alice.OwnCard!));
        await PostReplyAsync(carol, "Alice", ReplyOf(carol, "Carol", code));

        await ExpectDroppedAsync(alice, NoMatch);

        Assert.False(Assert.Single(alice.Peers).Verified);
    }

    // AC-10: the sender's signing key is known with another sealing key: the PeerBook.Add refusal, nothing changes
    // and the invite stays open.
    [Fact]
    public async Task Reply_WithAKnownSigningKeyAndAnotherSealingKey_GetsTheBookRefusal()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        PublicIdentity real = PeerCard.Parse(bob.OwnCard!);
        string lookalike = PeerCard.Format(new PublicIdentity("Bob", real.SigningKey, stranger.SealingKey));
        Assert.Null(alice.AddPeer(lookalike));
        Assert.Null(await alice.CreateInviteAsync());
        string code = alice.Invite!.Code;
        Assert.Null(await bob.AcceptInviteAsync(code));
        await bob.PollOnceAsync(CancellationToken.None);

        await ExpectDroppedAsync(alice, "A peer with this signing key is already added.");

        Assert.False(Assert.Single(alice.Peers).Verified);
        Assert.Equal(code, alice.Invite!.Code);
        Assert.Null(alice.InviteAcceptedBy);
    }

    // AC-10: the card's name equals a known peer's name with other keys: the sender is added Unverified, and the
    // known peer of that name becomes Unverified too (the lookalike rule of PeerBook.Add).
    [Fact]
    public async Task Reply_UnderAKnownPeersName_IsAddedUnverified()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        VerdictApp carol = net.Open("Carol", 3);
        Assert.Null(carol.SaveSettings("Bob", net.RelayUrl.AbsoluteUri));
        Assert.Null(alice.AddPeer(carol.OwnCard!));
        Assert.Null(alice.MarkVerified(carol.OwnId));
        Assert.Null(await alice.CreateInviteAsync());

        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));
        await Network.PollAsync(bob, alice);

        Assert.Equal([carol.OwnId, bob.OwnId], alice.Peers.Select(peer => peer.Id));
        Assert.All(alice.Peers, peer => Assert.Equal("Bob", peer.Name));
        Assert.All(alice.Peers, peer => Assert.False(peer.Verified));
        Assert.Equal(0, alice.RefusedCount);
        // Round 2: the app says that a verified peer of that name lost its verification.
        Assert.Equal(
            "This peer is not verified, and a peer you had verified under the same name is no longer verified "
            + "either. Compare both fingerprints before you trust them.",
            alice.InviteAcceptedWarning);
        // The invite is used all the same.
        Assert.Null(alice.Invite);
        alice = net.Reopen(alice, 1, null);
        Assert.All(alice.Peers, peer => Assert.False(peer.Verified));
    }

    // Security review nit 1: the auto-Verified decision compares the names as the pages show them. A name that
    // differs from a Verified peer's name, or from the own name, only in what SafeText.OneLine folds (a line break
    // or a tab to spaces, every hidden character to the same mark) is added Unverified; the known peer keeps its
    // flag (PeerBook.Add sees another name).
    [Theory]
    [InlineData("Bob\nDoe", "Bob Doe")]
    [InlineData("Bob\r\nDoe", "Bob Doe")]
    [InlineData("Bob\tDoe", "Bob    Doe")]
    [InlineData("Bob\u202EDoe", "Bob\u200BDoe")]
    [InlineData("Alice\nDoe", "Alice Doe")]
    // Round 3: what OneLine keeps and the pages still show alike: runs of spaces, outer spaces, other white space,
    // the soft hyphen and the zero-width joiners; a tab (four spaces after OneLine) reads as one space too.
    [InlineData("Bob  Doe", "Bob Doe")]
    [InlineData("Bob Doe ", "Bob Doe")]
    [InlineData(" Bob Doe", "Bob Doe")]
    [InlineData("Bob\u00A0Doe", "Bob Doe")]
    [InlineData("Bob\u2003Doe", "Bob Doe")]
    [InlineData("Bob\tDoe", "Bob Doe")]
    [InlineData("Bo\u00ADb Doe", "Bob Doe")]
    [InlineData("Bo\u200Cb Doe", "Bob Doe")]
    [InlineData("Bo\u200Db Doe", "Bob Doe")]
    [InlineData("Alice \u00A0Doe", "Alice Doe")]
    [InlineData("Al\u00ADice Doe", "Alice Doe")]
    // Round 4: every invisible code point and both ways to write a letter: an invisible operator, a variation
    // selector, a Hangul filler, a tag character, the combining grapheme joiner, a decomposed against a composed
    // letter (both ways round, and with an invisible code point between letter and mark), a fullwidth letter.
    [InlineData("Bo\u2063b Doe", "Bob Doe")]
    [InlineData("Bob\uFE0F Doe", "Bob Doe")]
    [InlineData("Bo\u3164b Doe", "Bob Doe")]
    [InlineData("Bo\u1160b Doe", "Bob Doe")]
    [InlineData("Bo\U000E0062b Doe", "Bob Doe")]
    [InlineData("Bo\u034Fb Doe", "Bob Doe")]
    [InlineData("Bo\u061Cb Doe", "Bob Doe")]
    [InlineData("Zoe\u0308 Doe", "Zo\u00EB Doe")]
    [InlineData("Zo\u00EB Doe", "Zoe\u0308 Doe")]
    [InlineData("Zoe\u2063\u0308 Doe", "Zo\u00EB Doe")]
    [InlineData("\uFF22ob Doe", "Bob Doe")]
    [InlineData("Al\u2063ice Doe", "Alice Doe")]
    // Round 5: a noncharacter counts as U+FFFD, so two names that differ only in which one they hold are one.
    [InlineData("Bo\uFFFEb Doe", "Bo\uFFFFb Doe")]
    [InlineData("Bo\uFFFEb Doe", "Bo\uFFFDb Doe")]
    [InlineData("Al\uFDD0ice Doe", "Al\uFFFEice Doe")]
    [InlineData("Alice\U000E0020 Do\uFE00e", "Alice Doe")]
    // Job 985: a blank filler in place of a space reads as a space too; inside a word it still reads as dropped.
    [InlineData("Bob\u2800Doe", "Bob Doe")]
    [InlineData("Bob\u3164Doe", "Bob Doe")]
    [InlineData("Bob\uFFA0Doe", "Bob Doe")]
    [InlineData("Alice\u2800Doe", "Alice Doe")]
    [InlineData("Alice\uFFA0Doe", "Alice Doe")]
    [InlineData("Bo\uFFA0b Doe", "Bob Doe")]
    [InlineData("Al\u3164ice Doe", "Alice Doe")]
    [InlineData("Bo\u115Fb Doe", "Bob Doe")]
    public async Task Reply_UnderANameThatReadsAsAKnownOrTheOwnName_IsAddedUnverified(string name, string taken)
    {
        Assert.NotEqual(taken, name);
        bool own = taken.StartsWith("Alice", StringComparison.Ordinal);
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Mallory", 2);
        VerdictApp carol = net.Open("Carol", 3);
        Assert.Null((own ? alice : carol).SaveSettings(taken, net.RelayUrl.AbsoluteUri));
        Assert.Null(bob.SaveSettings(name, net.RelayUrl.AbsoluteUri));
        Assert.Null(alice.AddPeer(carol.OwnCard!));
        Assert.Null(alice.MarkVerified(carol.OwnId));
        Assert.Null(await alice.CreateInviteAsync());

        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));
        await Network.PollAsync(bob, alice);

        Assert.Equal([carol.OwnId, bob.OwnId], alice.Peers.Select(peer => peer.Id));
        Assert.True(alice.Peers[0].Verified);
        Assert.Equal(name, alice.Peers[1].Name);
        Assert.False(alice.Peers[1].Verified);
        Assert.Equal(0, alice.RefusedCount);
        Assert.Null(alice.Invite);
        // Round 2: no known peer lost its flag, so the line names only the new peer.
        Assert.Equal(
            "This peer is not verified, because its name reads like your own or like a peer you know. "
            + "Compare fingerprints before you trust it.",
            alice.InviteAcceptedWarning);
    }

    // Round 5 (round 4 security finding 1): string.Normalize refuses U+FFFE, and a name may hold it. Whether it is
    // in the reply's card, in a stored peer or in the own name, the reply is handled and Receive does not throw;
    // no name reads as another here, so the sender is marked Verified as usual.
    [Theory]
    [InlineData("reply", "Bo\uFFFEb")]
    [InlineData("peer", "Ca\uFFFErol")]
    [InlineData("own", "Al\uFFFEice")]
    [InlineData("reply", "\uFFFE")]
    [InlineData("reply", "Bo\uFFFFb")]
    [InlineData("peer", "Ca\uFDD0rol")]
    [InlineData("own", "Al\U0001FFFEice")]
    [InlineData("reply", "Bo\U0010FFFFb")]
    public async Task Reply_WithANoncharacterInAName_IsHandled(string where, string name)
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        VerdictApp carol = net.Open("Carol", 3);
        VerdictApp renamed = where == "reply" ? bob : where == "peer" ? carol : alice;
        Assert.Null(renamed.SaveSettings(name, net.RelayUrl.AbsoluteUri));
        Assert.Null(alice.AddPeer(carol.OwnCard!));
        Assert.Null(await alice.CreateInviteAsync());

        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));
        await Network.PollAsync(bob, alice);

        Assert.Equal([carol.OwnId, bob.OwnId], alice.Peers.Select(peer => peer.Id));
        Assert.Equal(where == "peer" ? name : "Carol", alice.Peers[0].Name);
        Assert.Equal(where == "reply" ? name : "Bob", alice.Peers[1].Name);
        Assert.True(alice.Peers[1].Verified);
        Assert.Equal(0, alice.RefusedCount);
        Assert.Null(alice.Invite);
        Assert.Null(alice.InviteAcceptedWarning);
    }

    // Round 2 (feedback 1): the exact name of a known peer that was not verified clears nothing, so the line is the
    // plain one; a new invite clears the line with the note.
    [Fact]
    public async Task Reply_UnderTheNameOfAnUnverifiedPeer_WarnsWithoutACleared_AndANewInviteClearsIt()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        VerdictApp carol = net.Open("Carol", 3);
        Assert.Null(carol.SaveSettings("Bob", net.RelayUrl.AbsoluteUri));
        Assert.Null(alice.AddPeer(carol.OwnCard!));
        Assert.Null(await alice.CreateInviteAsync());
        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));

        await Network.PollAsync(bob, alice);

        Assert.All(alice.Peers, peer => Assert.False(peer.Verified));
        Assert.Equal(RequestService.InviteAcceptedUnverified, alice.InviteAcceptedWarning);
        Assert.Null(await alice.CreateInviteAsync());
        Assert.Null(alice.InviteAcceptedWarning);
        Assert.Null(alice.InviteAcceptedBy);
    }

    // AC-11: peers.json cannot be saved while A takes the reply (another program holds the identity lock and the
    // store does not wait): the blob stays on the relay, the invite stays open, and the next poll takes it.
    [Fact]
    public async Task Reply_WhenThePeersFileCannotBeSaved_StaysOnTheRelay_AndIsTakenOnTheNextPoll()
    {
        VerdictApp alice = net.Open("Alice", 1, peerStore: net.ImpatientPeers("Alice"));
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(await alice.CreateInviteAsync());
        string code = alice.Invite!.Code;
        Assert.Null(await bob.AcceptInviteAsync(code));
        await bob.PollOnceAsync(CancellationToken.None);
        RelayMessage waiting = Assert.Single(await net.ClientFor(KeysOf("Alice")).FetchAsync(CancellationToken.None));

        bool taken;
        using (net.HoldLock("Alice"))
        {
            taken = alice.Service.Receive(waiting);
            await alice.PollOnceAsync(CancellationToken.None);
        }

        Assert.False(taken);
        Assert.Empty(alice.Peers);
        ContactsFolder.AssertNoContacts(net.FolderOf("Alice"));
        Assert.Equal(code, alice.Invite!.Code);
        Assert.Null(alice.InviteAcceptedBy);
        Assert.Equal(0, alice.RefusedCount);
        RelayMessage kept = Assert.Single(await net.ClientFor(KeysOf("Alice")).FetchAsync(CancellationToken.None));
        Assert.Equal(waiting.Id, kept.Id);

        await alice.PollOnceAsync(CancellationToken.None);

        PeerView peer = Assert.Single(alice.Peers);
        Assert.Equal(bob.OwnId, peer.Id);
        Assert.True(peer.Verified);
        Assert.Null(alice.Invite);
        Assert.Empty(await net.ClientFor(KeysOf("Alice")).FetchAsync(CancellationToken.None));
    }

    // Job 824 AC-1, AC-5: once the reply is taken, the used invite's code is cleared.
    [Fact]
    public async Task Reply_Taken_ClearsTheUsedCode()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        List<InviteCode> codes = Collect(alice);
        Assert.Null(await alice.CreateInviteAsync());
        InviteCode code = Assert.Single(codes);
        Assert.False(code.IsCleared);
        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));

        await Network.PollAsync(bob, alice);

        Assert.Equal(bob.OwnId, Assert.Single(alice.Peers).Id);
        Assert.True(code.IsCleared);
    }

    // Job 824 AC-5: an invite dropped at its expiry is cleared when the next invite is made.
    [Fact]
    public async Task ExpiredInvite_IsClearedWhenItIsDropped()
    {
        VerdictApp alice = net.Open("Alice", 1);
        List<InviteCode> codes = Collect(alice);
        Assert.Null(await alice.CreateInviteAsync());
        net.Clock.Advance(RequestService.InviteLifetime - TimeSpan.FromSeconds(1));
        Assert.Null(await alice.CreateInviteAsync());
        Assert.False(codes[0].IsCleared);
        net.Clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Null(await alice.CreateInviteAsync());

        Assert.Equal(3, codes.Count);
        Assert.True(codes[0].IsCleared);
        Assert.False(codes[1].IsCleared);
        Assert.False(codes[2].IsCleared);
    }

    // Job 824 AC-5: the 17th invite evicts the oldest, whose code is cleared; the others stay.
    [Fact]
    public async Task SeventeenInvites_TheEvictedCodeIsCleared()
    {
        VerdictApp alice = net.Open("Alice", 1);
        List<InviteCode> codes = Collect(alice);
        for (int i = 0; i < RequestService.MaxOpenInvites + 1; i++)
        {
            Assert.Null(await alice.CreateInviteAsync());
        }

        Assert.Equal(17, codes.Count);
        Assert.True(codes[0].IsCleared);
        Assert.All(codes.Skip(1), code => Assert.False(code.IsCleared));
    }

    // Job 824 AC-5: a refused reply (the proof of another code) leaves the open code uncleared, and its valid reply
    // is still taken.
    [Fact]
    public async Task Reply_Refused_LeavesTheOpenCodeUncleared()
    {
        (VerdictApp alice, VerdictApp bob) = await InviterWithAPeerAsync();
        List<InviteCode> codes = Collect(alice);
        Assert.Null(await alice.CreateInviteAsync());
        InviteCode code = Assert.Single(codes);
        InviteCode other = InviteCode.Create(new FixedRandomSource(77), Encoding.UTF8.GetBytes(alice.OwnCard!));
        await PostReplyAsync(stranger, "Alice", ReplyOf(stranger, "Mallory", other));

        await ExpectDroppedAsync(alice, NoMatch);

        Assert.False(code.IsCleared);
        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));
        await Network.PollAsync(bob, alice);
        Assert.True(alice.Peers.Single(peer => peer.Id == bob.OwnId).Verified);
        Assert.True(code.IsCleared);
    }

    // Job 824 AC-5: CreateInviteAsync returns a refusal (Full, NotOffered, an error status): its code is cleared.
    [Theory]
    [InlineData(429, RequestService.InviteRelayFull)]
    [InlineData(404, RequestService.InviteNotOffered)]
    [InlineData(500, RequestService.RelayUnreachable)]
    public async Task Create_Refused_ClearsItsCode(int status, string expected)
    {
        using RelaySwitch relay = new() { Answers = (System.Net.HttpStatusCode)status };
        VerdictApp alice = net.Open("Alice", 1, relaySwitch: relay);
        List<InviteCode> codes = Collect(alice);

        Assert.Equal(expected, await alice.CreateInviteAsync());

        Assert.True(Assert.Single(codes).IsCleared);
        Assert.Null(alice.Invite);
    }

    // Job 824 AC-5: the relay is down.
    [Fact]
    public async Task Create_RelayDown_ClearsItsCode()
    {
        using RelaySwitch relay = new() { Down = true };
        VerdictApp alice = net.Open("Alice", 1, relaySwitch: relay);
        List<InviteCode> codes = Collect(alice);

        Assert.Equal(RequestService.RelayUnreachable, await alice.CreateInviteAsync());

        Assert.True(Assert.Single(codes).IsCleared);
    }

    // Job 824 AC-6: Dispose clears every code that was still open.
    [Fact]
    public async Task Dispose_ClearsEveryOpenCode()
    {
        VerdictApp alice = net.Open("Alice", 1);
        List<InviteCode> codes = Collect(alice);
        Assert.Null(await alice.CreateInviteAsync());
        Assert.Null(await alice.CreateInviteAsync());
        Assert.All(codes, code => Assert.False(code.IsCleared));

        alice.Dispose();

        Assert.Equal(2, codes.Count);
        Assert.All(codes, code => Assert.True(code.IsCleared));
    }

    /// <summary>Every code <paramref name="app"/> makes or parses (job 824's seam), in order.</summary>
    private static List<InviteCode> Collect(VerdictApp app)
    {
        List<InviteCode> codes = [];
        app.Service.InviteCodeMade = codes.Add;
        return codes;
    }

    /// <summary>Alice with one Unverified peer (Carol), so <c>peers.json</c> exists for the byte compare, and
    /// Bob, who is no peer of Alice yet.</summary>
    private async Task<(VerdictApp Alice, VerdictApp Bob)> InviterWithAPeerAsync()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        VerdictApp carol = net.Open("Carol", 3);
        Assert.Null(alice.AddPeer(carol.OwnCard!));
        await Task.CompletedTask;
        return (alice, bob);
    }

    private string PeersFile(string name)
    {
        return Path.Combine(net.FolderOf(name), PeerStore.FileName);
    }

    private InstanceKeys KeysOf(string name)
    {
        return new KeyStore(Instances.Curve, new FixedRandomSource(99)).LoadOrCreate(net.FolderOf(name));
    }

    /// <summary>The reply payload <paramref name="keys"/> would send under <paramref name="name"/> for
    /// <paramref name="code"/>: its own card and the proof over it.</summary>
    private static byte[] ReplyOf(InstanceKeys keys, string name, InviteCode code)
    {
        string card = PeerCard.Format(keys.Identity(name));
        return InviteReplyMessages.Payload(card, code.ReplyProof(Encoding.UTF8.GetBytes(card)));
    }

    private Task PostReplyAsync(InstanceKeys from, string to, byte[] payload)
    {
        return PostAsync(from, to, InviteReplyMessages.Kind, payload);
    }

    private Task PostAsync(InstanceKeys from, string to, string kind, byte[] payload)
    {
        byte[] blob = Instances.Envelope.Seal(
            from, KeysOf(to).Identity(to), kind, payload, new FixedRandomSource(41));
        return PostBlobAsync(from, to, blob);
    }

    private async Task PostBlobAsync(InstanceKeys from, string to, byte[] blob)
    {
        RelayPostResult result = await net.ClientFor(from).PostAsync(
            KeysOf(to).SigningKey, blob, CancellationToken.None);
        Assert.NotNull(result.MessageId);
    }

    /// <summary>One poll of <paramref name="app"/>: the waiting blob is dropped (count +1 with the fixed reason) and
    /// deleted from the relay; the peer list, its flags and <c>peers.json</c> (byte for byte) are unchanged, and
    /// nothing is sent.</summary>
    private async Task ExpectDroppedAsync(VerdictApp app, string reason)
    {
        string file = PeersFile(app.OwnName);
        byte[]? before = File.Exists(file) ? File.ReadAllBytes(file) : null;
        (string Id, string Name, bool Verified)[] peersBefore =
            app.Peers.Select(peer => (peer.Id, peer.Name, peer.Verified)).ToArray();
        int refusedBefore = app.RefusedCount;
        string? acceptedBefore = app.InviteAcceptedBy;

        await app.PollOnceAsync(CancellationToken.None);

        Assert.Equal(reason, app.LastRefusal);
        Assert.Equal(refusedBefore + 1, app.RefusedCount);
        Assert.Equal(before, File.Exists(file) ? File.ReadAllBytes(file) : null);
        Assert.Equal(peersBefore, app.Peers.Select(peer => (peer.Id, peer.Name, peer.Verified)).ToArray());
        Assert.Equal(acceptedBefore, app.InviteAcceptedBy);
        Assert.Equal(0, app.Undelivered);
        Assert.Empty(await net.ClientFor(KeysOf(app.OwnName)).FetchAsync(CancellationToken.None));
    }

    private void AssertInNoFile(string name, params string[] codes)
    {
        string[] files = Directory.GetFiles(net.FolderOf(name), "*", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        foreach (string file in files)
        {
            string text = Encoding.Latin1.GetString(File.ReadAllBytes(file));
            Assert.DoesNotContain("verdict-invite", text, StringComparison.Ordinal);
            foreach (string code in codes)
            {
                string[] parts = code.Split('.');
                Assert.DoesNotContain(parts[1], text, StringComparison.Ordinal);
                Assert.DoesNotContain(parts[2], text, StringComparison.Ordinal);
                Assert.DoesNotContain(InviteCode.Parse(code).Id, text, StringComparison.Ordinal);
                // The secret as raw bytes, too.
                string raw = Encoding.Latin1.GetString(System.Buffers.Text.Base64Url.DecodeFromChars(parts[1]));
                Assert.DoesNotContain(raw, text, StringComparison.Ordinal);
            }
        }
    }
}
