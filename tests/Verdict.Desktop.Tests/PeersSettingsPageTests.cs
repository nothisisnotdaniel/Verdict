using AngleSharp.Dom;
using Bunit;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>AC-1: the Peers page (own card, copy, paste) and the Settings page refusals.</summary>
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

        Assert.Equal(alice.OwnCard, CardText(cut.Find("textarea.card")));
        cut.Find("button.copy").Click();

        cut.WaitForAssertion(() => Assert.Equal("Copied.", cut.Find(".note").TextContent), Wait.Limit);
        Assert.Single(context.JSInterop.Invocations, call => call.Identifier == "verdictCopy");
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
        Assert.Equal(["Bob"], cut.FindAll("li.peer").Select(peer => peer.TextContent));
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
        Assert.False(File.Exists(Path.Combine(net.FolderOf("Alice"), PeerStore.FileName)));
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

    [Theory]
    [InlineData("   ", "https://relay.example/", VerdictApp.NameBlank)]
    [InlineData("Alice", "http://relay.example/", VerdictApp.RelayRefused)]
    [InlineData("Alice", "ftp://relay.example/", VerdictApp.RelayRefused)]
    [InlineData("Alice", "relay.example", VerdictApp.RelayRefused)]
    [InlineData("Alice", "https://user:pw@relay.example/", VerdictApp.RelayRefused)]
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
        };
    }
}
