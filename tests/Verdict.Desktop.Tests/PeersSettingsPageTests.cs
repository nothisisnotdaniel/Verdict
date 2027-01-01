using AngleSharp.Dom;
using Bunit;
using Verdict.Core.Identity;
using Verdict.Core.Tests.Identity;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>AC-1: the Peers page (own card, copy, paste) and the Settings page refusals. Job 720 AC-6 to AC-8: the
/// fingerprints, the compare step and the Verified flag.</summary>
public sealed class PeersSettingsPageTests : IDisposable
{
    private readonly Network net = new();
    private readonly Pages pages = new();

    public void Dispose()
    {
        pages.Dispose();
        net.Dispose();
    }

    [Fact]
    public void Peers_ShowsOwnCard_CopyWritesIt()
    {
        VerdictApp alice = net.Open("Alice", 1);
        Bunit.BunitContext context = pages.For(alice);
        context.JSInterop.SetupVoid("verdictCopy", alice.OwnCard).SetVoidResult();
        IRenderedComponent<PeersPage> cut = context.Render<PeersPage>();

        Assert.Equal(alice.OwnCard, CardText(cut.Find("textarea.own-card-text")));
        cut.Find("button.copy").Click();

        cut.WaitForAssertion(() => Assert.Equal("Copied.", cut.Find(".note").TextContent), Wait.Limit);
        Assert.Single(context.JSInterop.Invocations, call => call.Identifier == "verdictCopy");
    }

    [Theory]
    [InlineData("en", "Add a peer", "Paste a peer card or an invite code.")]
    [InlineData("de", "Kontakt hinzufügen", "Kontaktkarte oder Einladungscode einfügen.")]
    public void Peers_AddPeerHint_FollowsHeadingAndIsDescribedBy(string language, string heading, string hint)
    {
        VerdictApp alice = net.Open("Alice", 1);
        Assert.Null(alice.SetLanguage(language));
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);

        IElement h2 = cut.Find("section.add-peer h2");
        IElement hintElement = cut.Find("#add-peer-hint");
        Assert.Equal(heading, h2.TextContent);
        Assert.Equal("add-peer-hint", h2.NextElementSibling?.Id);
        Assert.Equal(hint, hintElement.TextContent);
        Assert.Contains("hint", hintElement.ClassList);
        Assert.Contains("helper-note", hintElement.ClassList);
        Assert.Null(hintElement.GetAttribute("style"));
        Assert.Equal("add-peer-hint", cut.Find("#add-peer-card").GetAttribute("aria-describedby"));
    }

    [Fact]
    public void Peers_PasteCard_AddsPeerAndSaves()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);

        cut.Find("textarea.paste").Change(bob.OwnCard!);
        cut.Find("button.add").Click();

        Assert.Empty(cut.FindAll(".error"));
        Assert.Equal(["Bob"], cut.FindAll("li.peer .name").Select(peer => peer.TextContent));
        Assert.True(File.Exists(Path.Combine(net.FolderOf("Alice"), PeerStore.FileName)));
        using HttpClient http = new();
        using VerdictApp reopened = new(Options("Alice", http));
        Assert.Equal(["Bob"], reopened.Peers.Select(peer => peer.Name));
    }

    [Theory]
    [InlineData("not a card")]
    [InlineData("")]
    public void Peers_BadCard_FixedMessageNothingChanged(string card)
    {
        VerdictApp alice = net.Open("Alice", 1);
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);

        cut.Find("textarea.paste").Change(card);
        cut.Find("button.add").Click();

        string expected = Refusal(() => Verdict.Core.Identity.PeerCard.Parse(card));
        Assert.Equal(expected, cut.Find(".error").TextContent);
        Assert.Empty(alice.Peers);
        ContactsFolder.AssertNoContacts(net.FolderOf("Alice"));
    }

    [Fact]
    public void Peers_OwnOrKnownCard_BookRefusalNothingChanged()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        string file = Path.Combine(net.FolderOf("Alice"), PeerStore.FileName);
        byte[] before = File.ReadAllBytes(file);
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);

        cut.Find("textarea.paste").Change(alice.OwnCard!);
        cut.Find("button.add").Click();
        string ownRefusal = cut.Find(".error").TextContent;
        cut.Find("textarea.paste").Change(bob.OwnCard!);
        cut.Find("button.add").Click();
        string knownRefusal = cut.Find(".error").TextContent;

        Assert.False(string.IsNullOrEmpty(ownRefusal));
        Assert.False(string.IsNullOrEmpty(knownRefusal));
        Assert.DoesNotContain("Bob", knownRefusal, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.Equal(["Bob"], alice.Peers.Select(peer => peer.Name));
    }

    // Job 720 AC-6: the own fingerprint and each peer's fingerprint and status. Job 748 AC-8: each is the
    // fingerprint of both keys of the card.
    [Fact]
    public void Peers_ShowsOwnAndPeerFingerprintsAndStatus()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(alice.AddPeer(bob.OwnCard!));

        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);

        PublicIdentity aliceCard = PeerCard.Parse(alice.OwnCard!);
        PublicIdentity bobCard = PeerCard.Parse(bob.OwnCard!);
        Assert.Equal(Convert(alice.OwnId), aliceCard.SigningKey);
        Assert.Equal(Fingerprint.Of(aliceCard.SigningKey, aliceCard.SealingKey), alice.OwnFingerprint);
        Assert.Equal(Fingerprint.Of(bobCard.SigningKey, bobCard.SealingKey), bob.OwnFingerprint);
        Assert.NotEqual(alice.OwnFingerprint, bob.OwnFingerprint);
        Assert.Equal("Your fingerprint", cut.Find("code.own-fingerprint").GetAttribute("aria-label"));
        Assert.Equal(alice.OwnFingerprint, cut.Find("code.own-fingerprint").TextContent);
        IElement row = Row(cut, bob.OwnId);
        Assert.Equal(bob.OwnFingerprint, row.QuerySelector("code.fingerprint")!.TextContent);
        Assert.Equal("Unverified", row.QuerySelector(".verification")!.TextContent);
        Assert.Equal("Verify", row.QuerySelector("button.verify")!.TextContent);
        Assert.Null(row.QuerySelector(".verified"));
    }

    // Job 748 AC-8: two instances that added each other show the same text for the same instance.
    [Fact]
    public void Peers_TwoInstancesShowTheSameFingerprintForTheSameInstance()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        Assert.Null(bob.AddPeer(alice.OwnCard!));
        using Pages bobPages = new();

        IRenderedComponent<PeersPage> atAlice = pages.Render<PeersPage>(alice);
        IRenderedComponent<PeersPage> atBob = bobPages.Render<PeersPage>(bob);
        atAlice.WaitForAssertion(
            () => Assert.NotNull(Row(atAlice, bob.OwnId).QuerySelector("code.fingerprint")), Wait.Limit);
        atBob.WaitForAssertion(
            () => Assert.NotNull(Row(atBob, alice.OwnId).QuerySelector("code.fingerprint")), Wait.Limit);

        string aliceOwn = atAlice.Find("code.own-fingerprint").TextContent;
        string bobOwn = atBob.Find("code.own-fingerprint").TextContent;
        Assert.Equal(alice.OwnFingerprint, aliceOwn);
        Assert.Equal(bob.OwnFingerprint, bobOwn);
        Assert.Equal(aliceOwn, Row(atBob, alice.OwnId).QuerySelector("code.fingerprint")!.TextContent);
        Assert.Equal(bobOwn, Row(atAlice, bob.OwnId).QuerySelector("code.fingerprint")!.TextContent);
        Assert.Equal(alice.OwnFingerprint, Assert.Single(bob.Peers).Fingerprint);
        Assert.Equal(bob.OwnFingerprint, Assert.Single(alice.Peers).Fingerprint);
    }

    // Job 748 AC-8: a card with the same signing key and name but another sealing key shows another fingerprint.
    [Fact]
    public void Peers_ACardWithAnotherSealingKeyShowsAnotherFingerprint()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        PublicIdentity bobCard = PeerCard.Parse(bob.OwnCard!);
        PublicIdentity swapped = new(bobCard.Name, bobCard.SigningKey, Instances.Keys(99).SealingKey);
        Assert.Null(alice.AddPeer(PeerCard.Format(swapped)));

        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);
        cut.WaitForAssertion(
            () => Assert.NotNull(Row(cut, bob.OwnId).QuerySelector("code.fingerprint")), Wait.Limit);

        string shown = Row(cut, bob.OwnId).QuerySelector("code.fingerprint")!.TextContent;
        Assert.Equal(Fingerprint.Of(swapped.SigningKey, swapped.SealingKey), shown);
        Assert.NotEqual(bob.OwnFingerprint, shown);
    }

    // Job 748 AC-9: the stored value is the fingerprint of both keys, and a new instance on the folder shows the
    // peer Verified.
    [Fact]
    public void SetPeerVerified_StoresTheTwoKeyFingerprint_AndANewInstanceShowsVerified()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        PublicIdentity bobCard = PeerCard.Parse(bob.OwnCard!);

        Assert.Null(alice.MarkVerified(bob.OwnId));

        string file = Path.Combine(net.FolderOf("Alice"), PeerStore.FileName);
        using System.Text.Json.JsonDocument saved = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(file));
        System.Text.Json.JsonElement stored = Assert.Single(saved.RootElement.GetProperty("peers").EnumerateArray());
        Assert.Equal(bob.OwnCard, stored.GetProperty("card").GetString());
        Assert.Equal(
            Fingerprint.Of(bobCard.SigningKey, bobCard.SealingKey), stored.GetProperty("verified").GetString());
        PeerView reopened = Assert.Single(Reopened("Alice"));
        Assert.True(reopened.Verified);
        Assert.Equal(bob.OwnFingerprint, reopened.Fingerprint);
    }

    // Job 720 AC-6: the own fingerprint shows before a name is set (no card yet). Job 748 AC-8: it is the
    // fingerprint of both own keys (read from the key files; both exist, so nothing is written).
    [Fact]
    public void Peers_OwnFingerprintWithoutAName()
    {
        using Solo solo = new();
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(solo.App);

        Assert.Equal("Set your name in Settings to get your card.", cut.Find(".own-card .hint").TextContent);
        Assert.Equal(solo.App.OwnFingerprint, cut.Find("code.own-fingerprint").TextContent);
        Assert.Equal(14, solo.App.OwnFingerprint.Length);
        Assert.Null(solo.App.OwnCard);
        InstanceKeys own = new KeyStore(Instances.Curve, new FixedRandomSource(200)).LoadOrCreate(solo.Folder);
        Assert.Equal(Fingerprint.Of(own.SigningKey, own.SealingKey), solo.App.OwnFingerprint);
    }

    // Job 720 AC-7: Verify opens one compare step at a time with both fingerprints; Cancel changes and saves nothing.
    [Fact]
    public void Peers_VerifyOpensCompareStep_CancelChangesNothing()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        PublicIdentity eve = new("<b>Eve</b>\u0001", Verdict.Core.Tests.Identity.Instances.Bytes(70),
            Verdict.Core.Tests.Identity.Instances.Bytes(110));
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        Assert.Null(alice.AddPeer(PeerCard.Format(eve)));
        string file = Path.Combine(net.FolderOf("Alice"), PeerStore.FileName);
        byte[] before = File.ReadAllBytes(file);
        string eveId = alice.Peers[1].Id;
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);
        Assert.Empty(cut.FindAll(".compare"));

        Row(cut, bob.OwnId).QuerySelector("button.verify")!.Click();
        Row(cut, eveId).QuerySelector("button.verify")!.Click();

        IElement compare = Assert.Single(cut.FindAll(".compare"));
        Assert.Same(compare, Row(cut, eveId).QuerySelector(".compare"));
        Assert.Equal(
            ["Your fingerprint", "<b>Eve</b>\uFFFD's fingerprint"],
            compare.QuerySelectorAll("h3").Select(heading => heading.TextContent));
        Assert.Equal(
            [alice.OwnFingerprint, Fingerprint.Of(eve.SigningKey, eve.SealingKey)],
            compare.QuerySelectorAll("code.fingerprint").Select(code => code.TextContent));
        Assert.Equal(
            ["Cancel", "They match: mark verified"],
            compare.QuerySelectorAll("button").Select(button => button.TextContent));
        Assert.Empty(cut.FindAll("b"));

        cut.Find(".compare button.cancel").Click();

        Assert.Empty(cut.FindAll(".compare"));
        Assert.Equal("Unverified", Row(cut, eveId).QuerySelector(".verification")!.TextContent);
        Assert.All(alice.Peers, peer => Assert.False(peer.Verified));
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    // Job 720 AC-7, AC-8: confirming marks the peer Verified and saves it; Remove verification saves it Unverified.
    [Fact]
    public void Peers_ConfirmMarksVerifiedAndSaves_RemoveVerificationSavesUnverified()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        int changes = 0;
        alice.Changed += () => Interlocked.Increment(ref changes);
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);

        Row(cut, bob.OwnId).QuerySelector("button.verify")!.Click();
        cut.Find(".compare button.confirm").Click();

        cut.WaitForAssertion(
            () => Assert.Equal("Verified", Row(cut, bob.OwnId).QuerySelector(".verification")!.TextContent),
            Wait.Limit);
        Assert.Empty(cut.FindAll(".compare"));
        Assert.NotNull(Row(cut, bob.OwnId).QuerySelector(".verified"));
        Assert.Equal("Remove verification", Row(cut, bob.OwnId).QuerySelector("button.unverify")!.TextContent);
        Assert.True(Volatile.Read(ref changes) >= 1);
        Assert.True(Reopened("Alice").Single().Verified);

        Row(cut, bob.OwnId).QuerySelector("button.unverify")!.Click();

        cut.WaitForAssertion(
            () => Assert.Equal("Unverified", Row(cut, bob.OwnId).QuerySelector(".verification")!.TextContent),
            Wait.Limit);
        Assert.False(Reopened("Alice").Single().Verified);
        Assert.Empty(cut.FindAll(".verify-error"));
    }

    // Job 720 AC-8: an unknown id is refused and nothing is saved.
    [Fact]
    public void SetPeerVerified_UnknownPeer_Refused()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        string file = Path.Combine(net.FolderOf("Alice"), PeerStore.FileName);
        byte[] before = File.ReadAllBytes(file);

        Assert.Equal("The peer is not known.", alice.MarkVerified("unknown"));
        Assert.Equal("The peer is not known.", alice.MarkVerified(alice.OwnId));

        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.False(Assert.Single(alice.Peers).Verified);
    }

    // Job 720 AC-8, job 745 AC-15: a failed save gives the fixed text and the old flag stays, in the book and in
    // the file. The save is made to fail by another holder of the identity lock (as Context writing at that
    // moment) and a store that does not wait for it.
    [Fact]
    public void Peers_SaveFails_FixedMessageOldFlagKept()
    {
        VerdictApp alice = net.Open("Alice", 1, peerStore: net.ImpatientPeers("Alice"));
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        Assert.Null(alice.MarkVerified(bob.OwnId));
        string file = Path.Combine(net.FolderOf("Alice"), PeerStore.FileName);
        byte[] before = File.ReadAllBytes(file);
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);

        using (net.HoldLock("Alice"))
        {
            Row(cut, bob.OwnId).QuerySelector("button.unverify")!.Click();

            cut.WaitForAssertion(
                () => Assert.Equal(RequestService.FolderInUse, cut.Find(".verify-error").TextContent), Wait.Limit);
        }

        Assert.Equal("The change could not be saved.", RequestService.SaveFailed);
        Assert.True(Assert.Single(alice.Peers).Verified);
        Assert.Equal("Verified", Row(cut, bob.OwnId).QuerySelector(".verification")!.TextContent);
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    // Job 745 AC-15: while another program holds the identity lock past the wait limit, AddPeer and
    // SetPeerVerified give SaveFailed and change neither the book nor the file; afterwards both work again.
    [Fact]
    public void Peers_LockHeld_SaveFailedNothingChanged()
    {
        VerdictApp alice = net.Open("Alice", 1, peerStore: net.ImpatientPeers("Alice"));
        VerdictApp bob = net.Open("Bob", 2);
        VerdictApp carol = net.Open("Carol", 3);
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        string file = Path.Combine(net.FolderOf("Alice"), PeerStore.FileName);
        byte[] before = File.ReadAllBytes(file);

        using (net.HoldLock("Alice"))
        {
            Assert.Equal(RequestService.FolderInUse, alice.AddPeer(carol.OwnCard!));
            Assert.Equal(RequestService.FolderInUse, alice.MarkVerified(bob.OwnId));
            Assert.Equal(RequestService.FolderInUse, alice.RemovePeerVerification(bob.OwnId));

            PeerView only = Assert.Single(alice.Peers);
            Assert.Equal(bob.OwnId, only.Id);
            Assert.False(only.Verified);
            Assert.Equal(before, File.ReadAllBytes(file));
        }

        Assert.Null(alice.AddPeer(carol.OwnCard!));
        Assert.Null(alice.MarkVerified(bob.OwnId));
        Assert.Equal(2, alice.Peers.Count);
        Assert.True(alice.Peers.Single(peer => peer.Id == bob.OwnId).Verified);
    }

    // Job 746 AC-6: with peers.json deleted after the start, AddPeer and SetPeerVerified give SaveFailed, the
    // listed peers and their flags stay, and no new file (which would hold only the changed peer) is written.
    [Fact]
    public void Peers_FileGone_SaveFailedNothingChangedNoFileWritten()
    {
        VerdictApp alice = net.Open("Alice", 1, peerStore: net.ImpatientPeers("Alice"));
        VerdictApp bob = net.Open("Bob", 2);
        VerdictApp carol = net.Open("Carol", 3);
        VerdictApp dave = net.Open("Dave", 4);
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        Assert.Null(alice.AddPeer(carol.OwnCard!));
        Assert.Null(alice.MarkVerified(bob.OwnId));
        string file = Path.Combine(net.FolderOf("Alice"), PeerStore.FileName);
        byte[] before = File.ReadAllBytes(file);
        (string Id, bool Verified)[] peersBefore = alice.Peers.Select(peer => (peer.Id, peer.Verified)).ToArray();
        File.Delete(file);

        string? added = alice.AddPeer(dave.OwnCard!);
        string? verified = alice.MarkVerified(carol.OwnId);
        string? unverified = alice.RemovePeerVerification(bob.OwnId);

        Assert.Equal("The change could not be saved.", added);
        Assert.Equal(RequestService.SaveFailed, verified);
        Assert.Equal(RequestService.SaveFailed, unverified);
        Assert.Equal(peersBefore, alice.Peers.Select(peer => (peer.Id, peer.Verified)));
        Assert.Equal(2, peersBefore.Length);
        Assert.False(File.Exists(file));
        Assert.DoesNotContain(
            Directory.GetFiles(net.FolderOf("Alice")).Select(Path.GetFileName),
            name => name!.StartsWith(PeerStore.FileName, StringComparison.Ordinal));

        // With the file back, both work again and keep every peer.
        KeyStore.CreateOwnerOnly(file, before);
        Assert.Null(alice.AddPeer(dave.OwnCard!));
        Assert.Null(alice.MarkVerified(carol.OwnId));
        Assert.Equal(3, alice.Peers.Count);
        Assert.All(alice.Peers.Where(peer => peer.Id != dave.OwnId), peer => Assert.True(peer.Verified));
    }

    // Job 745 AC-14 (b): AddPeer and SetPeerVerified change the peers.json of now, so a peer another program on the
    // data folder added since the start is kept, and Peers lists it.
    [Fact]
    public void Peers_AddedByAnotherProgram_KeptByAddAndVerify()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        VerdictApp carol = net.Open("Carol", 3);
        VerdictApp dave = net.Open("Dave", 4);
        PeerStore other = new(net.FolderOf("Alice"), convertOlder: true);
        PublicIdentity own = OwnOf("Alice");
        PublicIdentity bobIdentity = OwnOf("Bob");
        PublicIdentity daveIdentity = OwnOf("Dave");

        other.Change(own, book =>
        {
            book.Add(bobIdentity);
            book.SetVerified(bobIdentity.SigningKey, true);
        });
        Assert.Null(alice.AddPeer(carol.OwnCard!));

        Assert.Equal(
            new[] { bob.OwnId, carol.OwnId }.Order(StringComparer.Ordinal),
            alice.Peers.Select(peer => peer.Id).Order(StringComparer.Ordinal));
        Assert.True(alice.Peers.Single(peer => peer.Id == bob.OwnId).Verified);
        Assert.Equal(2, other.Load(own).Peers.Count);

        other.Change(own, book => book.Add(daveIdentity));
        Assert.Null(alice.MarkVerified(carol.OwnId));

        PeerBook onDisk = other.Load(own);
        Assert.Equal(3, onDisk.Peers.Count);
        Assert.True(onDisk.IsVerified(bobIdentity.SigningKey));
        Assert.False(onDisk.IsVerified(daveIdentity.SigningKey));
        Assert.Equal(
            new[] { bob.OwnId, carol.OwnId, dave.OwnId }.Order(StringComparer.Ordinal),
            alice.Peers.Select(peer => peer.Id).Order(StringComparer.Ordinal));
        Assert.True(alice.Peers.Single(peer => peer.Id == carol.OwnId).Verified);

        // A peer only the other program added can be verified here as well.
        Assert.Null(alice.MarkVerified(dave.OwnId));
        Assert.True(other.Load(own).IsVerified(daveIdentity.SigningKey));
    }

    // Job 822 AC-1, AC-5: the card on disk changes (another name, same keys) between Verify and "They match": the
    // peer stays Unverified, the message shows in the page's language, the compare box stays open with the new
    // card; a second "They match" marks that card Verified.
    [Theory]
    [InlineData("en", "The peer's card changed while you compared. Compare the fingerprints again.",
        "Unverified", "Verified", "Bobby's fingerprint")]
    [InlineData("de", "Die Kontaktkarte hat sich geändert, während Sie verglichen haben. Vergleichen Sie die "
        + "Fingerabdrücke noch einmal.", "Nicht bestätigt", "Bestätigt", "Fingerabdruck von Bobby")]
    public void Peers_CardChangedWhileComparing_StaysUnverified_ThenNewCardMarks(
        string language, string text, string unverified, string verified, string heading)
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(alice.SetLanguage(language));
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        PublicIdentity bobCard = PeerCard.Parse(bob.OwnCard!);
        PublicIdentity bobby = new("Bobby", bobCard.SigningKey, bobCard.SealingKey);
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);

        Row(cut, bob.OwnId).QuerySelector("button.verify")!.Click();
        Assert.Equal(bob.OwnFingerprint, cut.FindAll(".compare code.fingerprint")[1].TextContent);
        byte[] changed = WriteBook("Alice", bobby);
        cut.Find(".compare button.confirm").Click();

        cut.WaitForAssertion(() => Assert.Equal(text, cut.Find("p.verify-error").TextContent), Wait.Limit);
        Assert.Equal("alert", cut.Find("p.verify-error").GetAttribute("role"));
        Assert.Equal(unverified, Row(cut, bob.OwnId).QuerySelector(".verification")!.TextContent);
        Assert.False(Assert.Single(Reopened("Alice")).Verified);
        Assert.Equal(changed, File.ReadAllBytes(PeersFile("Alice")));

        // AC-5: the box is still open for Bob and shows the new card.
        IElement compare = Assert.Single(cut.FindAll(".compare"));
        Assert.Same(compare, Row(cut, bob.OwnId).QuerySelector(".compare"));
        Assert.Equal(heading, compare.QuerySelectorAll("h3")[1].TextContent);
        Assert.Equal(Fingerprint.Of(bobby), compare.QuerySelectorAll("code.fingerprint")[1].TextContent);

        cut.Find(".compare button.confirm").Click();

        cut.WaitForAssertion(
            () => Assert.Equal(verified, Row(cut, bob.OwnId).QuerySelector(".verification")!.TextContent),
            Wait.Limit);
        Assert.Empty(cut.FindAll(".compare"));
        Assert.Empty(cut.FindAll(".verify-error"));
        PeerView reopened = Assert.Single(Reopened("Alice"));
        Assert.True(reopened.Verified);
        Assert.Equal("Bobby", reopened.Name);
        Assert.Equal(Fingerprint.Of(bobby), StoredVerified("Alice"));
    }

    // Job 822 AC-5: a new sealing key (same signing key and name) while comparing: the refusal, then the box shows
    // the new fingerprint, and "They match" marks that card.
    [Fact]
    public void Peers_SealingKeyChangedWhileComparing_BoxShowsNewFingerprint_ThenMarks()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        VerdictApp carol = net.Open("Carol", 3);
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        PublicIdentity bobCard = PeerCard.Parse(bob.OwnCard!);
        PublicIdentity rekeyed = new("Bob", bobCard.SigningKey, PeerCard.Parse(carol.OwnCard!).SealingKey);
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);

        Row(cut, bob.OwnId).QuerySelector("button.verify")!.Click();
        WriteBook("Alice", rekeyed);
        cut.Find(".compare button.confirm").Click();

        cut.WaitForAssertion(
            () => Assert.Equal(RequestService.PeerCardChanged, cut.Find("p.verify-error").TextContent), Wait.Limit);
        Assert.NotEqual(bob.OwnFingerprint, Fingerprint.Of(rekeyed));
        Assert.Equal(
            Fingerprint.Of(rekeyed), Row(cut, bob.OwnId).QuerySelectorAll(".compare code.fingerprint")[1].TextContent);
        Assert.Equal("Unverified", Row(cut, bob.OwnId).QuerySelector(".verification")!.TextContent);

        cut.Find(".compare button.confirm").Click();

        cut.WaitForAssertion(
            () => Assert.Equal("Verified", Row(cut, bob.OwnId).QuerySelector(".verification")!.TextContent),
            Wait.Limit);
        Assert.True(Assert.Single(Reopened("Alice")).Verified);
        Assert.Equal(Fingerprint.Of(rekeyed), StoredVerified("Alice"));
    }

    // Job 822 AC-4: each kind of change is refused with PeerCardChanged and nothing is written: (a) another name
    // with the same keys, (b) another sealing key with the same signing key and name.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MarkPeerVerified_CardChanged_RefusedNothingWritten(bool rename)
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        VerdictApp carol = net.Open("Carol", 3);
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        PublicIdentity bobCard = PeerCard.Parse(bob.OwnCard!);
        PublicIdentity changedCard = rename
            ? new PublicIdentity("Bobby", bobCard.SigningKey, bobCard.SealingKey)
            : new PublicIdentity("Bob", bobCard.SigningKey, PeerCard.Parse(carol.OwnCard!).SealingKey);
        PeerView captured = alice.Peers.Single();
        int changes = 0;
        alice.Changed += () => Interlocked.Increment(ref changes);

        byte[] changed = WriteBook("Alice", changedCard);
        string? refusal = alice.MarkPeerVerified(captured);

        Assert.Equal(RequestService.PeerCardChanged, refusal);
        Assert.Equal(changed, File.ReadAllBytes(PeersFile("Alice")));
        Assert.False(Assert.Single(Reopened("Alice")).Verified);
        // The book on disk is taken into memory (nothing written), and Changed fires so the page refreshes.
        PeerView now = Assert.Single(alice.Peers);
        Assert.Equal(changedCard.Name, now.Name);
        Assert.Equal(Fingerprint.Of(changedCard), now.Fingerprint);
        Assert.False(now.Verified);
        Assert.True(Volatile.Read(ref changes) >= 1);
    }

    // Job 822 AC-2: the unchanged compared card marks Verified, also through the async form.
    [Fact]
    public async Task MarkPeerVerified_UnchangedCard_MarksVerified()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        VerdictApp carol = net.Open("Carol", 3);
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        Assert.Null(alice.AddPeer(carol.OwnCard!));

        Assert.Null(alice.MarkPeerVerified(alice.Peers.Single(peer => peer.Id == bob.OwnId)));
        Assert.Null(await alice.MarkPeerVerifiedAsync(alice.Peers.Single(peer => peer.Id == carol.OwnId)));

        Assert.All(Reopened("Alice"), peer => Assert.True(peer.Verified));
    }

    // Job 822 AC-6: an unknown id or the own id is PeerUnknown from both forms (nothing saved), also with a
    // fingerprint and name taken from a real card.
    [Fact]
    public async Task MarkPeerVerified_UnknownOrOwnId_PeerUnknownNothingSaved()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        PeerView shown = alice.Peers.Single();
        byte[] before = File.ReadAllBytes(PeersFile("Alice"));
        PeerView unknown = new()
        {
            Id = "unknown", Name = shown.Name, Fingerprint = shown.Fingerprint, Verified = false,
        };
        PeerView own = new()
        {
            Id = alice.OwnId, Name = alice.OwnName, Fingerprint = alice.OwnFingerprint, Verified = false,
        };

        Assert.Equal(RequestService.PeerUnknown, alice.MarkPeerVerified(unknown));
        Assert.Equal(RequestService.PeerUnknown, alice.MarkPeerVerified(own));
        Assert.Equal(RequestService.PeerUnknown, await alice.MarkPeerVerifiedAsync(unknown));
        Assert.Equal(RequestService.PeerUnknown, await alice.MarkPeerVerifiedAsync(own));
        Assert.Equal(RequestService.PeerUnknown, alice.RemovePeerVerification("unknown"));
        Assert.Equal(RequestService.PeerUnknown, await alice.RemovePeerVerificationAsync(alice.OwnId));

        Assert.Equal(before, File.ReadAllBytes(PeersFile("Alice")));
        Assert.False(Assert.Single(alice.Peers).Verified);
    }

    // Job 822: the changed peers.json another program writes (Alice's own key and the one card), and its bytes.
    private byte[] WriteBook(string name, PublicIdentity peer)
    {
        PeerBook changed = new(OwnOf(name));
        changed.Add(peer);
        new PeerStore(net.FolderOf(name), convertOlder: true).Save(changed);
        return File.ReadAllBytes(PeersFile(name));
    }

    private string PeersFile(string name)
    {
        return Path.Combine(net.FolderOf(name), PeerStore.FileName);
    }

    // The verified field of the one stored peer.
    private string? StoredVerified(string name)
    {
        using System.Text.Json.JsonDocument saved =
            System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(PeersFile(name)));
        return Assert.Single(saved.RootElement.GetProperty("peers").EnumerateArray())
            .GetProperty("verified").GetString();
    }

    private PublicIdentity OwnOf(string name)
    {
        return new KeyStore(Instances.Curve, new FixedRandomSource(99)).LoadOrCreate(net.FolderOf(name)).Identity(name);
    }

    // Job 725 AC-9: a request over the per-asker cap is dropped; Settings shows the fixed reason with the count.
    [Fact]
    public async Task Settings_ShowsCapRefusal()
    {
        VerdictApp alice = net.Open("Alice", 1, caps: new InboundCaps { OpenPerAsker = 1 });
        VerdictApp bob = net.Open("Bob", 2);
        Network.Introduce(alice, bob);
        for (int i = 0; i < 2; i++)
        {
            ProposeDraft draft = new() { Question = "<b>Which?</b>" };
            draft.Options[0].Title = "One";
            draft.Options[1].Title = "Two";
            draft.Deciders.Add(alice.OwnId);
            Assert.Null(bob.Send(draft).Error);
        }

        await Network.PollAsync(bob, alice);
        IRenderedComponent<SettingsPage> cut = pages.Render<SettingsPage>(alice);

        cut.WaitForAssertion(() => Assert.Equal("1", cut.Find("p.refused-count").TextContent), Wait.Limit);
        Assert.Equal(RequestService.AskerFull, cut.Find("p.last-refusal").TextContent);
        Assert.DoesNotContain("Which", cut.Find("p.last-refusal").TextContent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("   ", "https://relay.example/", RequestService.NameBlank)]
    [InlineData("Alice", "http://relay.example/", RequestService.RelayRefused)]
    [InlineData("Alice", "ftp://relay.example/", RequestService.RelayRefused)]
    [InlineData("Alice", "relay.example", RequestService.RelayRefused)]
    [InlineData("Alice", "https://user:pw@relay.example/", RequestService.RelayRefused)]
    public void Settings_Refused_FixedMessageNothingChanged(string name, string relay, string expected)
    {
        VerdictApp alice = net.Open("Alice", 1);
        string file = Path.Combine(net.FolderOf("Alice"), SettingsStore.FileName);
        byte[] before = File.ReadAllBytes(file);
        IRenderedComponent<SettingsPage> cut = pages.Render<SettingsPage>(alice);

        cut.Find("input.name").Change(name);
        cut.Find("input.relay").Change(relay);
        cut.Find("button.save").Click();

        Assert.Equal(expected, cut.Find(".error").TextContent);
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.Equal("Alice", alice.OwnName);
    }

    [Theory]
    [InlineData("https://relay.example/")]
    [InlineData("http://127.0.0.1:5080/")]
    [InlineData("http://localhost:5080/")]
    [InlineData("")]
    public void Settings_Saved(string relay)
    {
        VerdictApp alice = net.Open("Alice", 1);
        IRenderedComponent<SettingsPage> cut = pages.Render<SettingsPage>(alice);

        cut.Find("input.name").Change("Alice B.");
        cut.Find("input.relay").Change(relay);
        cut.Find("button.save").Click();

        Assert.Equal("Saved.", cut.Find(".note").TextContent);
        Assert.Equal("Alice B.", new SettingsStore(net.FolderOf("Alice")).Load().Name);
        Assert.Equal(relay.Length == 0 ? null : relay, alice.RelayUrl);
    }

    // Job 736: focus moves into the compare step, Cancel returns it to that peer's Verify button.
    private (BunitContext Context, IRenderedComponent<PeersPage> Cut, string Bob, string Eve) FocusPage()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        PublicIdentity eve = new("Eve", Verdict.Core.Tests.Identity.Instances.Bytes(70),
            Verdict.Core.Tests.Identity.Instances.Bytes(110));
        Assert.Null(alice.AddPeer(bob.OwnCard!));
        Assert.Null(alice.AddPeer(PeerCard.Format(eve)));
        BunitContext context = pages.For(alice);
        IRenderedComponent<PeersPage> cut = context.Render<PeersPage>();
        return (context, cut, bob.OwnId, alice.Peers.Single(peer => peer.Name == "Eve").Id);
    }

    [Fact]
    public void Peers_VerifyFocusesCompareBox_WithLabel()
    {
        (BunitContext context, IRenderedComponent<PeersPage> cut, string bob, _) = FocusPage();

        Row(cut, bob).QuerySelector("button.verify")!.Click();

        cut.WaitForAssertion(() => Assert.Single(context.JSInterop.VerifyFocusAsyncInvoke(1)), Wait.Limit);
        IElement compare = cut.Find(".compare");
        Assert.Equal("-1", compare.GetAttribute("tabindex"));
        Assert.Equal("group", compare.GetAttribute("role"));
        Assert.Equal("Compare fingerprints", compare.GetAttribute("aria-label"));
        Assert.Equal(compare.GetAttribute("blazor:elementreference"), FocusedReference(context, 0));
    }

    [Fact]
    public void Peers_CancelFocusesThatPeersVerifyButton()
    {
        (BunitContext context, IRenderedComponent<PeersPage> cut, string bob, string eve) = FocusPage();
        Row(cut, bob).QuerySelector("button.verify")!.Click();
        cut.WaitForAssertion(() => Assert.Single(context.JSInterop.VerifyFocusAsyncInvoke(1)), Wait.Limit);

        cut.Find(".compare button.cancel").Click();

        cut.WaitForAssertion(() => Assert.Equal(2, context.JSInterop.VerifyFocusAsyncInvoke(2).Count), Wait.Limit);
        Assert.Empty(cut.FindAll(".compare"));
        IElement button = Row(cut, bob).QuerySelector("button.verify")!;
        Assert.Equal(
            button.GetAttribute("blazor:elementreference"),
            FocusedReference(context, 1));
        Assert.NotEqual(
            Row(cut, eve).QuerySelector("button.verify")!.GetAttribute("blazor:elementreference"),
            FocusedReference(context, 1));
    }

    [Fact]
    public void Peers_ConfirmGivesNoFurtherFocus()
    {
        (BunitContext context, IRenderedComponent<PeersPage> cut, string bob, _) = FocusPage();
        Row(cut, bob).QuerySelector("button.verify")!.Click();
        cut.WaitForAssertion(() => Assert.Single(context.JSInterop.VerifyFocusAsyncInvoke(1)), Wait.Limit);

        cut.Find(".compare button.confirm").Click();

        cut.WaitForAssertion(() => Assert.Equal("Verified", Row(cut, bob).QuerySelector(".verification")!.TextContent),
            Wait.Limit);
        Assert.Single(context.JSInterop.Invocations, call => call.Identifier.EndsWith("focus"));
    }

    [Fact]
    public void Peers_SecondVerifyMovesFocusToNewBox()
    {
        (BunitContext context, IRenderedComponent<PeersPage> cut, string bob, string eve) = FocusPage();
        Row(cut, bob).QuerySelector("button.verify")!.Click();
        cut.WaitForAssertion(() => Assert.Single(context.JSInterop.VerifyFocusAsyncInvoke(1)), Wait.Limit);

        Row(cut, eve).QuerySelector("button.verify")!.Click();

        cut.WaitForAssertion(() => Assert.Equal(2, context.JSInterop.VerifyFocusAsyncInvoke(2).Count), Wait.Limit);
        Assert.Single(cut.FindAll(".compare"));
        Assert.NotNull(Row(cut, eve).QuerySelector(".compare"));
        Assert.Equal(
            cut.Find(".compare").GetAttribute("blazor:elementreference"), FocusedReference(context, 1));
    }

    [Fact]
    public void Peers_FocusFailureKeepsCompareStepWithoutError()
    {
        (BunitContext context, IRenderedComponent<PeersPage> cut, string bob, _) = FocusPage();
        context.JSInterop.SetupVoid("Blazor._internal.domWrapper.focus", _ => true)
            .SetException(new Microsoft.JSInterop.JSException("x"));

        Row(cut, bob).QuerySelector("button.verify")!.Click();

        cut.WaitForAssertion(() => Assert.Single(context.JSInterop.Invocations,
            call => call.Identifier.EndsWith("focus")), Wait.Limit);
        Assert.Single(cut.FindAll(".compare"));
        Assert.Empty(cut.FindAll(".error"));
    }

    private static string? FocusedReference(BunitContext context, int index)
    {
        return context.JSInterop.Invocations
            .Where(call => call.Identifier.EndsWith("focus")).ElementAt(index).Arguments[0]
            is Microsoft.AspNetCore.Components.ElementReference reference ? reference.Id : null;
    }

    private static IElement Row(IRenderedComponent<PeersPage> cut, string id)
    {
        return cut.FindAll("li.peer").Single(row => row.GetAttribute("data-id") == id);
    }

    private static byte[] Convert(string id)
    {
        return System.Buffers.Text.Base64Url.DecodeFromChars(id);
    }

    private List<PeerView> Reopened(string name)
    {
        using HttpClient http = new();
        using VerdictApp reopened = new(Options(name, http));
        return reopened.Peers.ToList();
    }

    private static string CardText(IElement area)
    {
        return area.GetAttribute("value") ?? area.TextContent;
    }

    private static string Refusal(Action action)
    {
        return Assert.Throws<Verdict.Core.Identity.IdentityException>(action).Message;
    }

    private VerdictAppOptions Options(string name, HttpClient http)
    {
        return new VerdictAppOptions
        {
            Folder = net.FolderOf(name),
            Time = net.Clock,
            Random = new Verdict.Core.Tests.Identity.FixedRandomSource(50),
            Nonces = new Verdict.Core.Tests.Relay.FakeNonceSource(),
            Curve = Verdict.Core.Tests.Identity.Instances.Curve,
            Http = http,
            SystemCulture = TestCulture.English,
        };
    }
}
