using System.Net;
using System.Net.Http.Headers;
using System.Text;
using AngleSharp.Dom;
using Bunit;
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
                Assert.Equal(VerdictApp.InviteRelayFull, cut.Find(".invite-error").TextContent);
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
                Assert.Equal(VerdictApp.InviteNotFound, cut.Find(".add-peer .error").TextContent);
                Assert.False(cut.Find("button.add").HasAttribute("aria-busy"));
            },
            Wait.Limit);
        Assert.Equal("alert", cut.Find(".add-peer .error").GetAttribute("role"));
        Assert.Equal(code, BoxText(cut));
        Assert.Empty(cut.FindAll("li.peer"));
        Assert.False(cut.Find("button.add").HasAttribute("aria-busy"));
    }

    // AC-11: text with the invite prefix never goes to AddPeer, so a bad code gets the invite text.
    [Fact]
    public void AddPeer_ABadInviteCode_ShowsTheInviteRefusal()
    {
        VerdictApp bob = net.Open("Bob", 2);
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(bob);

        cut.Find("textarea.paste").Change("verdict-invite-v1.broken");
        cut.Find("button.add").Click();

        cut.WaitForAssertion(
            () => Assert.Equal("The invite code is not valid.", cut.Find(".add-peer .error").TextContent),
            Wait.Limit);
        Assert.Equal("verdict-invite-v1.broken", BoxText(cut));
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
                Assert.StartsWith("verdict-invite-v1.", CodeShown(cut), StringComparison.Ordinal);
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
