using System.Diagnostics;
using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Verdict.Core.Identity;
using Verdict.Core.Relay;
using Verdict.Core.Tests.Identity;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 819: the banner at the top of every page while Bob's peers.json cannot be read or is gone, so
/// Receive takes no mail; it goes by itself after the next poll once the file is back. A sends Bob a request
/// through the in-process relay; each test has its own trio, temp folders and fake clock. Every wait is for a named
/// state of the markup ("a .peer-file-banner exists" or "no .peer-file-banner exists"), bounded by Wait.Limit.
/// </summary>
public sealed class PeerFileBannerTests : IDisposable
{
    private const string English =
        "Your peer list can't be read, so new mail isn't received. Check the data folder or restore peers.json.";

    private const string German =
        "Ihre Kontaktliste kann nicht gelesen werden, daher wird keine neue Post empfangen. Prüfen Sie den "
        + "Datenordner oder stellen Sie peers.json wieder her.";

    private const string Unreadable = "{\"version\":2,\"peers\":[42]}";

    private static readonly string[] EnglishNav = ["Inbox", "Sent", "Drafts", "Propose", "Peers", "Settings"];

    private static readonly string[] GermanNav =
        ["Eingang", "Gesendet", "Entwürfe", "Vorschlagen", "Kontakte", "Einstellungen"];

    private readonly Trio trio = new();
    private readonly Pages pages = new();
    private readonly InstanceKeys bobKeys;
    private readonly string file;

    public PeerFileBannerTests()
    {
        bobKeys = new KeyStore(Instances.Curve, new FixedRandomSource(99)).LoadOrCreate(trio.Net.FolderOf("Bob"));
        file = Path.Combine(trio.Net.FolderOf("Bob"), PeerStore.FileName);
    }

    public void Dispose()
    {
        pages.Dispose();
        trio.Dispose();
    }

    // AC-1, AC-4, AC-6, AC-7: an unreadable peers.json shows the banner on every page while the request waits on
    // the relay; the old bytes back, the next poll takes the request and the banner goes.
    [Fact]
    public async Task UnreadableFile_BannerOnEveryPage_GoneWhenRestored()
    {
        byte[] valid = await SendAndKeepAsync();
        File.WriteAllText(file, Unreadable);
        IRenderedComponent<App> cut = Render(trio.B);
        string[] peersBefore = trio.B.Peers.Select(peer => peer.Id).ToArray();

        await trio.B.PollOnceAsync(CancellationToken.None);

        IElement banner = WaitForBanner(cut);
        Assert.True(trio.B.PeerFileUnreadable);
        Assert.Equal(English, banner.TextContent);
        Assert.Equal("alert", banner.GetAttribute("role"));
        Assert.Equal("P", banner.TagName);
        Assert.Equal(["notice", "peer-file-banner"], banner.ClassList.Order(StringComparer.Ordinal));
        Assert.Empty(banner.Children);
        AssertBannerOnEveryPage(cut, EnglishNav, English);
        Assert.Empty(trio.B.Inbox);
        Assert.Equal(0, trio.B.RefusedCount);
        Assert.Null(trio.B.LastRefusal);
        Assert.Equal(peersBefore, trio.B.Peers.Select(peer => peer.Id));
        Assert.Single(await trio.Net.ClientFor(bobKeys).FetchAsync(CancellationToken.None));

        File.WriteAllBytes(file, valid);
        await trio.B.PollOnceAsync(CancellationToken.None);

        WaitForNoBanner(cut);
        Assert.False(trio.B.PeerFileUnreadable);
        Assert.Single(trio.B.Inbox);
        Assert.Equal(0, trio.B.RefusedCount);
        Assert.Empty(await trio.Net.ClientFor(bobKeys).FetchAsync(CancellationToken.None));
    }

    // AC-1, AC-6, AC-7: a peers.json deleted after the app read it shows the banner on every page; created again
    // owner-only with its old bytes, the next poll takes the request and the banner goes.
    [Fact]
    public async Task GoneFile_BannerOnEveryPage_GoneWhenPutBack()
    {
        byte[] valid = await SendAndKeepAsync();
        File.Delete(file);
        IRenderedComponent<App> cut = Render(trio.B);
        string[] peersBefore = trio.B.Peers.Select(peer => peer.Id).ToArray();

        await trio.B.PollOnceAsync(CancellationToken.None);

        IElement banner = WaitForBanner(cut);
        Assert.True(trio.B.PeerFileUnreadable);
        Assert.Equal(English, banner.TextContent);
        Assert.Equal("alert", banner.GetAttribute("role"));
        AssertBannerOnEveryPage(cut, EnglishNav, English);
        Assert.Empty(trio.B.Inbox);
        Assert.Equal(0, trio.B.RefusedCount);
        Assert.Null(trio.B.LastRefusal);
        Assert.Equal(peersBefore, trio.B.Peers.Select(peer => peer.Id));
        Assert.False(File.Exists(file));
        Assert.Single(await trio.Net.ClientFor(bobKeys).FetchAsync(CancellationToken.None));

        KeyStore.CreateOwnerOnly(file, valid);
        await trio.B.PollOnceAsync(CancellationToken.None);

        WaitForNoBanner(cut);
        Assert.False(trio.B.PeerFileUnreadable);
        Assert.Single(trio.B.Inbox);
        Assert.Empty(await trio.Net.ClientFor(bobKeys).FetchAsync(CancellationToken.None));
    }

    // AC-1, AC-4: in German the banner has the German text on every page.
    [Fact]
    public async Task UnreadableFile_GermanBanner()
    {
        Assert.Null(trio.B.SetLanguage(VerdictSettings.LanguageGerman));
        byte[] valid = await SendAndKeepAsync();
        File.WriteAllText(file, Unreadable);
        IRenderedComponent<App> cut = Render(trio.B);

        await trio.B.PollOnceAsync(CancellationToken.None);

        IElement banner = WaitForBanner(cut);
        Assert.Equal(German, banner.TextContent);
        Assert.Equal("alert", banner.GetAttribute("role"));
        AssertBannerOnEveryPage(cut, GermanNav, German);

        File.WriteAllBytes(file, valid);
        await trio.B.PollOnceAsync(CancellationToken.None);

        WaitForNoBanner(cut);
    }

    // AC-7: the banner also goes when no mail is waiting: the blob left the relay while the file was unreadable,
    // and the next poll after the file is back clears it.
    [Fact]
    public async Task NoMailWaiting_BannerGoneWhenRestored()
    {
        byte[] valid = await SendAndKeepAsync();
        File.WriteAllText(file, Unreadable);
        IRenderedComponent<App> cut = Render(trio.B);
        await trio.B.PollOnceAsync(CancellationToken.None);
        WaitForBanner(cut);
        RelayClient client = trio.Net.ClientFor(bobKeys);
        RelayMessage waiting = Assert.Single(await client.FetchAsync(CancellationToken.None));
        Assert.True(await client.DeleteAsync(waiting.Id, CancellationToken.None));
        Assert.Empty(await client.FetchAsync(CancellationToken.None));

        await trio.B.PollOnceAsync(CancellationToken.None);
        Assert.True(trio.B.PeerFileUnreadable);
        File.WriteAllBytes(file, valid);
        await trio.B.PollOnceAsync(CancellationToken.None);

        WaitForNoBanner(cut);
        Assert.False(trio.B.PeerFileUnreadable);
        Assert.Empty(trio.B.Inbox);
    }

    // AC-5: with a readable peers.json no page shows the banner, after a poll too.
    [Fact]
    public async Task ReadableFile_NoBanner()
    {
        await SendAndKeepAsync();
        IRenderedComponent<App> cut = Render(trio.B);
        Assert.False(trio.B.PeerFileUnreadable);

        await trio.B.PollOnceAsync(CancellationToken.None);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".request")), Wait.Limit);
        Assert.False(trio.B.PeerFileUnreadable);
        AssertNoBannerOnEveryPage(cut);
    }

    // AC-5: a first start without peers.json is no unreadable file: no banner, after a poll too.
    [Fact]
    public async Task FirstStartWithoutFile_NoBanner()
    {
        VerdictApp dave = trio.Net.Open("Dave", 4);
        Assert.False(File.Exists(Path.Combine(trio.Net.FolderOf("Dave"), PeerStore.FileName)));
        IRenderedComponent<App> cut = Render(dave);

        await dave.PollOnceAsync(CancellationToken.None);

        Assert.False(dave.PeerFileUnreadable);
        AssertNoBannerOnEveryPage(cut);
    }

    /// <summary>A sends Bob the request and delivers it to the relay; Bob has not polled. Bob's valid peers.json
    /// bytes.</summary>
    private async Task<byte[]> SendAndKeepAsync()
    {
        byte[] valid = File.ReadAllBytes(file);
        Assert.Null(trio.A.Send(trio.Draft()).Error);
        await trio.A.PollOnceAsync(CancellationToken.None);
        return valid;
    }

    private IRenderedComponent<App> Render(VerdictApp app)
    {
        BunitContext context = pages.For(app);
        context.Services.AddSingleton(new StartResult(app, null));
        return context.Render<App>();
    }

    private static IElement WaitForBanner(IRenderedComponent<App> cut)
    {
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".peer-file-banner")), Wait.Limit);
        return cut.Find(".peer-file-banner");
    }

    private static void WaitForNoBanner(IRenderedComponent<App> cut)
    {
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".peer-file-banner")), Wait.Limit);
    }

    /// <summary>Clicks each sidebar page and checks the one banner there, first in the page body.</summary>
    private static void AssertBannerOnEveryPage(IRenderedComponent<App> cut, string[] nav, string text)
    {
        foreach (string label in nav)
        {
            Show(cut, label);
            IElement banner = Assert.Single(cut.FindAll(".peer-file-banner"));
            Assert.Equal(text, banner.TextContent);
            IElement? first = cut.Find("main .page-body").FirstElementChild;
            Assert.True(first?.ClassList.Contains("peer-file-banner"), label + ": the banner is not first");
        }
    }

    private static void AssertNoBannerOnEveryPage(IRenderedComponent<App> cut)
    {
        foreach (string label in EnglishNav)
        {
            Show(cut, label);
            Assert.Empty(cut.FindAll(".peer-file-banner"));
        }
    }

    private static void Show(IRenderedComponent<App> cut, string label)
    {
        // Find and click in one step on the renderer's dispatcher, so no render replaces the button in between;
        // a stale handler still seen (directly or wrapped) finds the button again until the limit.
        Stopwatch watch = Stopwatch.StartNew();
        bool clicked = false;
        while (!clicked)
        {
            try
            {
                cut.WaitForAssertion(() => Assert.Single(NavButtons(cut, label)), Wait.Limit);
                cut.InvokeAsync(() => NavButtons(cut, label).Single().Click()).GetAwaiter().GetResult();
                clicked = true;
            }
            catch (Exception exception) when (IsStaleHandler(exception) && watch.Elapsed < Wait.Limit)
            {
            }
        }

        cut.WaitForAssertion(() => Assert.Equal(label, cut.Find("h1.page-title").TextContent), Wait.Limit);
    }

    private static IEnumerable<IElement> NavButtons(IRenderedComponent<App> cut, string label)
    {
        return cut.FindAll("nav.nav button").Where(item => item.TextContent.Contains(
            label, StringComparison.Ordinal));
    }

    private static bool IsStaleHandler(Exception? exception)
    {
        for (Exception? current = exception; current != null; current = current.InnerException)
        {
            if (current is Bunit.Rendering.UnknownEventHandlerIdException)
            {
                return true;
            }

            if (current is AggregateException aggregate && aggregate.InnerExceptions.Any(IsStaleHandler))
            {
                return true;
            }
        }

        return false;
    }
}
