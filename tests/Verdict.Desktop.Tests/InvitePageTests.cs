using System.Net;
using System.Net.Http.Headers;
using System.Text;
using AngleSharp.Dom;
using Bunit;
using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Core.Tests.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 743 AC-10 and AC-11: the Peers page makes an invite code in "Your card" and takes one in "Add a
/// peer".</summary>
public sealed class InvitePageTests : IDisposable
{
    private readonly Network net = new();
    private readonly Pages pages = new();

    public void Dispose()
    {
        pages.Dispose();
        net.Dispose();
    }

    // AC-10
    [Fact]
    public void YourCard_CreateInviteCode_ShowsTheCodeItsLabelAndTheNote()
    {
        VerdictApp alice = net.Open("Alice", 1);
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);
        Assert.Equal("Create invite code", cut.Find("button.create-invite").TextContent);
        Assert.Empty(cut.FindAll("textarea.invite-code"));

        cut.Find("button.create-invite").Click();

        WaitForCode(cut);
        InviteView invite = alice.Invite!;
        IElement field = cut.Find("textarea.invite-code");
        // A textarea, as the card above it: the 63 characters wrap in a narrow window instead of scrolling.
        Assert.Equal(invite.Code, field.TextContent);
        Assert.True(field.HasAttribute("readonly"));
        Assert.Equal("Invite code", cut.Find("label[for='" + field.Id + "']").TextContent);
        Assert.Equal(
            "Valid until " + alice.Texts.Date(invite.ExpiresAt, net.Clock) + ". Works once.",
            cut.Find(".invite-note").TextContent);
        Assert.Empty(cut.FindAll(".invite-error"));
        Assert.False(cut.Find("button.create-invite").HasAttribute("disabled"));
    }

    // AC-10
    [Fact]
    public void YourCard_CopyInvite_WritesTheCode()
    {
        VerdictApp alice = net.Open("Alice", 1);
        BunitContext context = pages.For(alice);
        IRenderedComponent<PeersPage> cut = context.Render<PeersPage>();
        cut.Find("button.create-invite").Click();
        WaitForCode(cut);
        context.JSInterop.SetupVoid("verdictCopy", alice.Invite!.Code).SetVoidResult();

        cut.Find("button.copy-invite").Click();

        cut.WaitForAssertion(() => Assert.Equal("Copied.", cut.Find(".invite-copied").TextContent), Wait.Limit);
        Assert.Equal("status", cut.Find(".invite-copied").GetAttribute("role"));
        Assert.Equal("Copy invite code", cut.Find("button.copy-invite").GetAttribute("aria-label"));
    }

    // AC-10: without a name the button is hidden with the hint.
    [Fact]
    public void YourCard_WithoutAName_HasNoInviteButton()
    {
        using Solo solo = new();
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(solo.App);

        Assert.Single(cut.FindAll(".own-card .hint"));
        Assert.Empty(cut.FindAll("button.create-invite"));
        Assert.Empty(cut.FindAll("textarea.invite-code"));
    }

    // AC-10
    [Fact]
    public void YourCard_RelayRefuses_ShowsTheAlertAndNoCode()
    {
        using RelaySwitch relay = new() { Answers = HttpStatusCode.InsufficientStorage };
        VerdictApp alice = net.Open("Alice", 1, relaySwitch: relay);
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);

        cut.Find("button.create-invite").Click();

        // State: the alert shows the text.
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal(RequestService.InviteRelayFull, cut.Find(".invite-error").TextContent);
                Assert.False(cut.Find("button.create-invite").HasAttribute("disabled"));
            },
            Wait.Limit);
        Assert.Equal("alert", cut.Find(".invite-error").GetAttribute("role"));
        Assert.Empty(cut.FindAll("textarea.invite-code"));
    }

    // AC-10: the button is disabled while the upload runs, so two clicks make one invite. The upload is held open
    // by a task the test completes.
    [Fact]
    public void YourCard_WhileTheUploadRuns_TheButtonIsDisabled_AndTwoClicksMakeOneInvite()
    {
        using RelaySwitch relay = new();
        VerdictApp alice = net.Open("Alice", 1, relaySwitch: relay);
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        relay.Hold = release.Task;
        int before = relay.Calls;

        cut.Find("button.create-invite").Click();
        cut.WaitForAssertion(
            () => Assert.True(cut.Find("button.create-invite").HasAttribute("disabled")), Wait.Limit);
        Assert.Equal("true", cut.Find("button.create-invite").GetAttribute("aria-busy"));
        cut.Find("button.create-invite").Click();
        release.SetResult();

        WaitForCode(cut);
        Assert.Equal(before + 1, relay.Calls);
        Assert.False(cut.Find("button.create-invite").HasAttribute("aria-busy"));
    }

    // AC-10: once the invite expires, the next render shows no code.
    [Fact]
    public void YourCard_AfterExpiry_TheNextRenderShowsNoCode()
    {
        VerdictApp alice = net.Open("Alice", 1);
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);
        cut.Find("button.create-invite").Click();
        WaitForCode(cut);

        net.Clock.Advance(TimeSpan.FromMinutes(60));
        cut.Render();

        Assert.Empty(cut.FindAll("textarea.invite-code"));
        Assert.Empty(cut.FindAll(".invite-note"));
        Assert.Single(cut.FindAll("button.create-invite"));
    }

    // AC-11
    [Fact]
    public void AddPeer_PlaceholderNamesCardAndInviteCode()
    {
        VerdictApp alice = net.Open("Alice", 1);
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);

        Assert.Equal("Paste a peer's card or an invite code", cut.Find("textarea.paste").GetAttribute("placeholder"));
    }

    // AC-11
    [Fact]
    public async Task AddPeer_AnInviteCode_AddsTheInviterVerified_AndClearsTheBox()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(await alice.CreateInviteAsync());
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(bob);

        cut.Find("textarea.paste").Change("  " + alice.Invite!.Code + " \n");
        cut.Find("button.add").Click();

        // State: the peer list has one item with the Verified pill, and the Add button has no aria-busy.
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("Verified", Assert.Single(cut.FindAll("li.peer .verification")).TextContent);
                Assert.False(cut.Find("button.add").HasAttribute("aria-busy"));
            },
            Wait.Limit);
        IElement row = Assert.Single(cut.FindAll("li.peer"));
        Assert.Equal(alice.OwnId, row.GetAttribute("data-id"));
        Assert.Equal("Alice", row.QuerySelector(".name")!.TextContent);
        Assert.NotNull(row.QuerySelector(".verified"));
        Assert.Contains("is-verified", row.QuerySelector(".verification")!.ClassList);
        Assert.False(cut.Find("button.add").HasAttribute("disabled"));
        Assert.Equal("", BoxText(cut));
        Assert.Empty(cut.FindAll(".add-peer .error"));
    }

    // AC-11: while the fetch runs the Add button is disabled and busy. The fetch is held open by a task the test
    // completes.
    [Fact]
    public async Task AddPeer_WhileTheFetchRuns_TheAddButtonIsDisabledAndBusy()
    {
        using RelaySwitch relay = new();
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2, relaySwitch: relay);
        Assert.Null(await alice.CreateInviteAsync());
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(bob);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        relay.Hold = release.Task;
        int before = relay.Calls;

        cut.Find("textarea.paste").Change(alice.Invite!.Code);
        cut.Find("button.add").Click();
        cut.WaitForAssertion(
            () => Assert.Equal("true", cut.Find("button.add").GetAttribute("aria-busy")), Wait.Limit);
        Assert.True(cut.Find("button.add").HasAttribute("disabled"));
        Assert.Empty(cut.FindAll("li.peer"));
        cut.Find("button.add").Click();
        release.SetResult();

        // State: the Add button has no aria-busy and the peer is listed.
        cut.WaitForAssertion(
            () =>
            {
                Assert.False(cut.Find("button.add").HasAttribute("aria-busy"));
                Assert.Single(cut.FindAll("li.peer"));
            },
            Wait.Limit);
        Assert.False(cut.Find("button.add").HasAttribute("disabled"));
        Assert.Equal(before + 1, relay.Calls);
    }

    // AC-11: on a refusal the text stays and the alert shows it.
    [Fact]
    public void AddPeer_ARefusedInviteCode_KeepsTheTextAndShowsTheAlert()
    {
        VerdictApp bob = net.Open("Bob", 2);
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(bob);
        string code = InviteCode.Create(new FixedRandomSource(77), "any card"u8.ToArray()).Text;

        cut.Find("textarea.paste").Change(code);
        cut.Find("button.add").Click();

        // State: the alert shows the text.
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal(RequestService.InviteNotFound, cut.Find(".add-peer .error").TextContent);
                Assert.False(cut.Find("button.add").HasAttribute("aria-busy"));
            },
            Wait.Limit);
        Assert.Equal("alert", cut.Find(".add-peer .error").GetAttribute("role"));
        Assert.Equal(code, BoxText(cut));
        Assert.Empty(cut.FindAll("li.peer"));
        Assert.False(cut.Find("button.add").HasAttribute("aria-busy"));
    }

    // AC-11, job 749 AC-12: every text that starts with "verdict-invite-" goes to AcceptInviteAsync, never to
    // AddPeer, so a broken code, an old v1 code and an unknown version all get the invite text.
    [Theory]
    [InlineData("verdict-invite-v2.broken")]
    [InlineData("verdict-invite-v1.AAAAAAAAAAAAAAAAAAAAAA.AAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("verdict-invite-v9")]
    [InlineData("verdict-invite-")]
    public void AddPeer_ABadInviteCode_ShowsTheInviteRefusal(string code)
    {
        VerdictApp bob = net.Open("Bob", 2);
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(bob);

        cut.Find("textarea.paste").Change(code);
        cut.Find("button.add").Click();

        cut.WaitForAssertion(
            () => Assert.Equal("The invite code is not valid.", cut.Find(".add-peer .error").TextContent),
            Wait.Limit);
        Assert.Equal(code, BoxText(cut));
    }

    // Job 749 AC-12: after the reply is taken the inviter's page shows who accepted, and the used code is gone.
    [Fact]
    public async Task YourCard_AfterTheReplyIsTaken_ShowsWhoAccepted_AndNoCode()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);
        cut.Find("button.create-invite").Click();
        WaitForCode(cut);
        Assert.Empty(cut.FindAll("p.invite-accepted"));
        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));

        await Network.PollAsync(bob, alice);

        // State: the page shows p.invite-accepted and the new peer's row.
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal(
                    "Bob accepted your invite and is now in your peers.", cut.Find("p.invite-accepted").TextContent);
                Assert.Single(cut.FindAll("li.peer"));
            },
            Wait.Limit);
        Assert.Equal("status", cut.Find("p.invite-accepted").GetAttribute("role"));
        Assert.Empty(cut.FindAll("p.invite-accepted-warning"));
        Assert.Null(alice.Invite);
        Assert.Empty(cut.FindAll("textarea.invite-code"));
        Assert.Empty(cut.FindAll(".invite-note"));
        Assert.Equal("Verified", cut.Find("li.peer .verification").TextContent);
        Assert.Equal("Bob", cut.Find("li.peer .name").TextContent);
    }

    // Job 749 AC-12: the accepted note in German.
    [Fact]
    public async Task YourCard_AfterTheReplyIsTaken_InGerman()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(alice.SetLanguage("de"));
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);
        Assert.Null(await alice.CreateInviteAsync());
        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));

        await Network.PollAsync(bob, alice);

        cut.WaitForAssertion(
            () => Assert.Equal(
                "Bob hat Ihre Einladung angenommen und ist jetzt in Ihren Kontakten.",
                cut.Find("p.invite-accepted").TextContent),
            Wait.Limit);
    }

    // Job 749 AC-12: the invitee's name is peer text: the note shows it cleaned (no markup, no direction override,
    // one line), as the peer list does.
    [Fact]
    public async Task YourCard_TheAcceptedName_RendersThroughSafeText()
    {
        const string Name = "<b>Bo\u202Eb</b>\nMallory";
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(bob.SaveSettings(Name, net.RelayUrl.AbsoluteUri));
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);
        Assert.Null(await alice.CreateInviteAsync());
        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));

        await Network.PollAsync(bob, alice);

        cut.WaitForAssertion(
            () =>
            {
                Assert.Single(cut.FindAll("p.invite-accepted"));
                Assert.Single(cut.FindAll("li.peer"));
            },
            Wait.Limit);
        Assert.Equal(Name, alice.InviteAcceptedBy);
        IElement note = cut.Find("p.invite-accepted");
        Assert.Equal(
            SafeText.OneLine(Name) + " accepted your invite and is now in your peers.", note.TextContent);
        Assert.NotEqual(Name, SafeText.OneLine(Name));
        Assert.DoesNotContain('\u202E', note.TextContent);
        Assert.DoesNotContain('\n', note.TextContent);
        // The markup characters are text, not elements.
        Assert.Empty(note.Children);
        Assert.Contains("<b>", note.TextContent, StringComparison.Ordinal);
    }

    // Job 749 round 2 (AC-12): a reply under the name of a verified peer shows the fixed line that both are
    // unverified now (role alert), in English and German; a new invite clears it with the note.
    [Theory]
    [InlineData(
        "en",
        "This peer is not verified, and a peer you had verified under the same name is no longer verified either. "
        + "Compare both fingerprints before you trust them.")]
    [InlineData(
        "de",
        "Dieser Kontakt ist nicht bestätigt, und ein Kontakt, den Sie unter demselben Namen bestätigt hatten, "
        + "ist es auch nicht mehr. Vergleichen Sie beide Fingerabdrücke, bevor Sie ihnen vertrauen.")]
    public async Task YourCard_AReplyUnderAVerifiedPeersName_ShowsTheClearedLine(string language, string text)
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        VerdictApp carol = net.Open("Carol", 3);
        Assert.Null(carol.SaveSettings("Bob", net.RelayUrl.AbsoluteUri));
        Assert.Null(alice.AddPeer(carol.OwnCard!));
        Assert.Null(alice.MarkVerified(carol.OwnId));
        Assert.Null(alice.SetLanguage(language));
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);
        Assert.Null(await alice.CreateInviteAsync());
        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));

        await Network.PollAsync(bob, alice);

        // State: the page shows the note, the line and both peer rows.
        cut.WaitForAssertion(
            () =>
            {
                Assert.Single(cut.FindAll("p.invite-accepted"));
                Assert.Equal(text, cut.Find("p.invite-accepted-warning").TextContent);
                Assert.Equal(2, cut.FindAll("li.peer").Count);
            },
            Wait.Limit);
        Assert.Equal("alert", cut.Find("p.invite-accepted-warning").GetAttribute("role"));

        cut.Find("button.create-invite").Click();

        WaitForCode(cut);
        Assert.Empty(cut.FindAll("p.invite-accepted-warning"));
    }

    // Job 749 round 2 (AC-12): a name that only reads like the own name shows the plain line.
    [Theory]
    [InlineData(
        "en",
        "This peer is not verified, because its name reads like your own or like a peer you know. "
        + "Compare fingerprints before you trust it.")]
    [InlineData(
        "de",
        "Dieser Kontakt ist nicht bestätigt, weil sein Name wie Ihr eigener oder wie der eines bekannten Kontakts "
        + "aussieht. Vergleichen Sie die Fingerabdrücke, bevor Sie ihm vertrauen.")]
    public async Task YourCard_AReplyUnderANameLikeTheOwn_ShowsTheUnverifiedLine(string language, string text)
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        Assert.Null(alice.SaveSettings("Alice Doe", net.RelayUrl.AbsoluteUri));
        Assert.Null(bob.SaveSettings("Alice\nDoe", net.RelayUrl.AbsoluteUri));
        Assert.Null(alice.SetLanguage(language));
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);
        Assert.Null(await alice.CreateInviteAsync());
        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));

        await Network.PollAsync(bob, alice);

        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal(text, cut.Find("p.invite-accepted-warning").TextContent);
                Assert.Single(cut.FindAll("li.peer"));
            },
            Wait.Limit);
        Assert.NotEqual("Verified", cut.Find("li.peer .verification").TextContent);
    }

    // Job 749 AC-12: a newer invite clears the note.
    [Fact]
    public async Task YourCard_ANewInvite_ClearsTheAcceptedNote()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);
        Assert.Null(await alice.CreateInviteAsync());
        Assert.Null(await bob.AcceptInviteAsync(alice.Invite!.Code));
        await Network.PollAsync(bob, alice);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("p.invite-accepted")), Wait.Limit);

        cut.Find("button.create-invite").Click();

        WaitForCode(cut);
        Assert.Empty(cut.FindAll("p.invite-accepted"));
        Assert.Null(alice.InviteAcceptedBy);
    }

    // AC-11: a card still goes to AddPeer and is added Unverified.
    [Fact]
    public void AddPeer_ACard_IsAddedUnverifiedAsBefore()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(bob);

        cut.Find("textarea.paste").Change(alice.OwnCard!);
        cut.Find("button.add").Click();

        cut.WaitForAssertion(
            () => Assert.Equal("Unverified", Assert.Single(cut.FindAll("li.peer .verification")).TextContent),
            Wait.Limit);
        Assert.Equal("", BoxText(cut));
    }

    // AC-12: the inviter's name is peer text and renders through SafeText.OneLine.
    [Fact]
    public async Task AddPeer_TheInvitersName_RendersThroughSafeText()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        PublicIdentity real = PeerCard.Parse(alice.OwnCard!);
        const string Name = "Al‮ice\nMallory";
        byte[] card = Encoding.UTF8.GetBytes(
            PeerCard.Format(new PublicIdentity(Name, real.SigningKey, real.SealingKey)));
        InviteCode code = InviteCode.Create(new FixedRandomSource(77), card);
        using HttpRequestMessage request = new(HttpMethod.Post, "/invites/" + code.Id);
        request.Content = new ByteArrayContent(card);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using HttpResponseMessage planted = await net.RelayHttp().SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, planted.StatusCode);
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(bob);

        cut.Find("textarea.paste").Change(code.Text);
        cut.Find("button.add").Click();

        cut.WaitForAssertion(
            () =>
            {
                Assert.Single(cut.FindAll("li.peer"));
                Assert.False(cut.Find("button.add").HasAttribute("aria-busy"));
            },
            Wait.Limit);
        string shown = cut.Find("li.peer .name").TextContent;
        Assert.Equal(SafeText.OneLine(Name), shown);
        Assert.NotEqual(Name, shown);
        Assert.DoesNotContain('‮', shown);
        Assert.DoesNotContain('\n', shown);
    }

    // AC-12: the new texts in German.
    [Fact]
    public void YourCard_InGerman_ShowsTheGermanTexts()
    {
        VerdictApp alice = net.Open("Alice", 1);
        Assert.Null(alice.SetLanguage("de"));
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(alice);

        cut.Find("button.create-invite").Click();

        WaitForCode(cut);
        Assert.Equal("Einladungscode erstellen", cut.Find("button.create-invite").TextContent);
        Assert.Equal("Einladungscode", cut.Find("label[for='invite-code']").TextContent);
        Assert.StartsWith("Gültig bis ", cut.Find(".invite-note").TextContent, StringComparison.Ordinal);
        Assert.EndsWith(". Funktioniert einmal.", cut.Find(".invite-note").TextContent, StringComparison.Ordinal);
        Assert.Equal(
            "Karte oder Einladungscode eines Kontakts einfügen",
            cut.Find("textarea.paste").GetAttribute("placeholder"));
    }

    /// <summary>Waits for the state "the invite field holds a code and the create button is enabled again": the
    /// upload's own render (the code) and the click handler's last render (the button) have both happened, so
    /// nothing the page started is still to render.</summary>
    private static void WaitForCode(IRenderedComponent<PeersPage> cut)
    {
        cut.WaitForAssertion(
            () =>
            {
                Assert.StartsWith("verdict-invite-v2.", CodeShown(cut), StringComparison.Ordinal);
                Assert.False(cut.Find("button.create-invite").HasAttribute("disabled"));
            },
            Wait.Limit);
    }

    private static string CodeShown(IRenderedComponent<PeersPage> cut)
    {
        return cut.FindAll("textarea.invite-code").FirstOrDefault()?.TextContent ?? "";
    }

    private static string BoxText(IRenderedComponent<PeersPage> cut)
    {
        IElement box = cut.Find("textarea.paste");
        return box.GetAttribute("value") ?? box.TextContent;
    }
}
