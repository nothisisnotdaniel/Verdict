using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Verdict.Core;
using Verdict.Core.Relay;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 721: the relay state (Not set, Connecting, Connected, Offline) in <see cref="VerdictApp"/>, the
/// sidebar footer and the Settings line.</summary>
public sealed class RelayStatusTests : IDisposable
{
    private readonly Network net = new();
    private readonly Pages pages = new();

    public void Dispose()
    {
        pages.Dispose();
        net.Dispose();
    }

    // AC-1: no relay URL: NotSet; the sidebar button opens Settings; Settings says to enter a URL.
    [Fact]
    public void NoRelay_NotSet_SidebarButtonOpensSettings()
    {
        using Solo solo = new();
        Assert.Equal(RelayState.NotSet, solo.App.RelayState);
        Assert.Null(solo.App.LastContact);
        BunitContext context = pages.For(solo.App);
        context.Services.AddSingleton(new StartResult(solo.App, null));
        IRenderedComponent<App> cut = context.Render<App>();

        Assert.Equal(
            "No relay — set one in Settings", cut.Find(".sidebar-footer button.relay-status").TextContent.Trim());
        StaleClick.Click(cut, () => cut.Find(".sidebar-footer button.relay-status"));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("input.relay")), Wait.Limit);
        IElement current = Assert.Single(cut.FindAll("nav button[aria-current=page]"));
        Assert.Equal("Settings", current.QuerySelector(".nav-label")!.TextContent);
        Assert.Equal("No relay — enter a URL above", cut.Find("span.relay-inline-status").TextContent.Trim());
        Assert.Equal(0, solo.Handler.Calls);
    }

    // AC-2: a relay URL and no finished poll: Checking, "Connecting to relay…" with the host.
    [Fact]
    public void RelaySet_NoPollYet_Checking()
    {
        VerdictApp alice = net.Open("Alice", 1);

        Assert.Equal(RelayState.Checking, alice.RelayState);
        Assert.Null(alice.LastContact);
        Assert.Equal("localhost", alice.RelayHost);
        IRenderedComponent<RelayStatus> cut = pages.Render<RelayStatus>(alice);
        Assert.Equal("Connecting to relay…", cut.Find(".relay-label").TextContent);
        Assert.Equal("localhost", cut.Find(".relay-sub-line").TextContent);
        IRenderedComponent<RelayStatus> inline = pages.Render<RelayStatus>(alice, p => p.Add(x => x.Inline, true));
        Assert.Equal("Connecting to relay… · localhost", inline.Find(".relay-label").TextContent);
    }

    // AC-3: a poll that reached the relay: Connected, LastContact at the end of the poll, host as sub-line.
    [Fact]
    public async Task PollReachesRelay_Connected()
    {
        VerdictApp alice = net.Open("Alice", 1);
        IRenderedComponent<RelayStatus> sidebar = pages.Render<RelayStatus>(alice);
        IRenderedComponent<SettingsPage> settings = pages.Render<SettingsPage>(alice);
        net.Clock.Advance(TimeSpan.FromSeconds(42));

        await alice.PollOnceAsync(CancellationToken.None);

        Assert.Equal(RelayState.Connected, alice.RelayState);
        Assert.Equal(Network.Start.AddSeconds(42), alice.LastContact);
        sidebar.WaitForAssertion(
            () => Assert.Equal("Relay connected", sidebar.Find(".relay-label").TextContent), Wait.Limit);
        Assert.Equal("localhost", sidebar.Find(".relay-sub-line").TextContent);
        settings.WaitForAssertion(
            () => Assert.Equal("Relay connected · localhost", settings.Find(".relay-label").TextContent),
            Wait.Limit);
    }

    // AC-4: Connected, then the relay cannot be reached and 5 min pass: Offline, LastContact kept, "5 min ago".
    [Fact]
    public async Task RelayDown_Offline_LastContactMinutesAgo()
    {
        RelaySwitch network = new();
        VerdictApp alice = net.Open("Alice", 1, relaySwitch: network);
        await alice.PollOnceAsync(CancellationToken.None);
        DateTimeOffset contact = Network.Start;
        IRenderedComponent<RelayStatus> sidebar = pages.Render<RelayStatus>(alice);
        IRenderedComponent<SettingsPage> settings = pages.Render<SettingsPage>(alice);

        network.Down = true;
        net.Clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(59));
        await alice.PollOnceAsync(CancellationToken.None);

        Assert.Equal(RelayState.Offline, alice.RelayState);
        Assert.Equal(contact, alice.LastContact);
        sidebar.WaitForAssertion(
            () => Assert.Equal("Relay offline · retrying", sidebar.Find(".relay-label").TextContent), Wait.Limit);
        Assert.Equal("Last contact 5 min ago", sidebar.Find(".relay-sub-line").TextContent);
        settings.WaitForAssertion(
            () => Assert.Equal(
                "Relay offline · retrying (Last contact 5 min ago)", settings.Find(".relay-label").TextContent),
            Wait.Limit);
    }

    // AC-4: under one minute since the last contact: "just now".
    [Fact]
    public async Task RelayDown_UnderAMinute_JustNow()
    {
        RelaySwitch network = new();
        VerdictApp alice = net.Open("Alice", 1, relaySwitch: network);
        await alice.PollOnceAsync(CancellationToken.None);
        IRenderedComponent<RelayStatus> sidebar = pages.Render<RelayStatus>(alice);

        network.Down = true;
        net.Clock.Advance(TimeSpan.FromSeconds(30));
        await alice.PollOnceAsync(CancellationToken.None);

        Assert.Equal(RelayState.Offline, alice.RelayState);
        sidebar.WaitForAssertion(
            () => Assert.Equal("Last contact just now", sidebar.Find(".relay-sub-line").TextContent), Wait.Limit);
    }

    // AC-4: never reached since start: "No contact since start"; the outbox item keeps its retry schedule.
    [Fact]
    public async Task NeverReached_NoContactSinceStart_OutboxKeepsRetrying()
    {
        RelaySwitch network = new() { Down = true };
        VerdictApp alice = net.Open("Alice", 1, relaySwitch: network);
        VerdictApp bob = net.Open("Bob", 2);
        Network.Introduce(alice, bob);
        Assert.Null(alice.Send(Draft(bob)).Error);
        IRenderedComponent<RelayStatus> sidebar = pages.Render<RelayStatus>(alice);
        IRenderedComponent<SettingsPage> settings = pages.Render<SettingsPage>(alice);

        await alice.PollOnceAsync(CancellationToken.None);

        Assert.Equal(RelayState.Offline, alice.RelayState);
        Assert.Null(alice.LastContact);
        sidebar.WaitForAssertion(
            () => Assert.Equal("No contact since start", sidebar.Find(".relay-sub-line").TextContent), Wait.Limit);
        settings.WaitForAssertion(
            () => Assert.Equal(
                "Relay offline · retrying (No contact since start)", settings.Find(".relay-label").TextContent),
            Wait.Limit);
        OutboxItem item = Assert.Single(new FileOutboxStore(net.FolderOf("Alice")).Items);
        Assert.Equal(OutboxState.NotYetDelivered, item.State);
        Assert.Equal(1, item.Attempts);
        Assert.Equal(Network.Start + RelayOutbox.FirstRetry, item.NextAttemptAt);
        Assert.Equal(1, alice.Undelivered);
    }

    // AC-5: Offline turns Connected when the relay answers again at the next poll.
    [Fact]
    public async Task RelayBack_ConnectedAtNextPoll()
    {
        RelaySwitch network = new();
        VerdictApp alice = net.Open("Alice", 1, relaySwitch: network);
        IRenderedComponent<RelayStatus> sidebar = pages.Render<RelayStatus>(alice);
        network.Down = true;
        await alice.PollOnceAsync(CancellationToken.None);
        Assert.Equal(RelayState.Offline, alice.RelayState);
        sidebar.WaitForAssertion(
            () => Assert.Equal("Relay offline · retrying", sidebar.Find(".relay-label").TextContent), Wait.Limit);

        network.Down = false;
        net.Clock.Advance(TimeSpan.FromMinutes(1));
        await alice.PollOnceAsync(CancellationToken.None);

        Assert.Equal(RelayState.Connected, alice.RelayState);
        Assert.Equal(Network.Start.AddMinutes(1), alice.LastContact);
        sidebar.WaitForAssertion(
            () => Assert.Equal("Relay connected", sidebar.Find(".relay-label").TextContent), Wait.Limit);
    }

    // AC-5: the fetch fails but an outbox item is delivered: the relay was reached.
    [Fact]
    public async Task FetchFailsPostDelivered_Connected()
    {
        RelaySwitch network = new() { Down = true, GetsOnly = true };
        VerdictApp alice = net.Open("Alice", 1, relaySwitch: network);
        VerdictApp bob = net.Open("Bob", 2);
        Network.Introduce(alice, bob);
        Assert.Null(alice.Send(Draft(bob)).Error);

        await alice.PollOnceAsync(CancellationToken.None);

        Assert.Equal(0, alice.Undelivered);
        Assert.Equal(RelayState.Connected, alice.RelayState);
        Assert.Equal(Network.Start, alice.LastContact);
    }

    // AC-6: another relay URL resets to Checking with no last contact; a blank URL sets NotSet; pages follow.
    [Fact]
    public async Task SaveSettings_ResetsState_PagesFollow()
    {
        VerdictApp alice = net.Open("Alice", 1);
        await alice.PollOnceAsync(CancellationToken.None);
        Assert.Equal(RelayState.Connected, alice.RelayState);
        IRenderedComponent<RelayStatus> sidebar = pages.Render<RelayStatus>(alice);
        IRenderedComponent<SettingsPage> settings = pages.Render<SettingsPage>(alice);
        int changes = 0;
        alice.Changed += () => Interlocked.Increment(ref changes);

        Assert.Null(alice.SaveSettings("Alice", "http://127.0.0.1:9/"));

        Assert.Equal(RelayState.Checking, alice.RelayState);
        Assert.Null(alice.LastContact);
        Assert.Equal("127.0.0.1", alice.RelayHost);
        Assert.True(Volatile.Read(ref changes) >= 1);
        sidebar.WaitForAssertion(
            () => Assert.Equal("Connecting to relay…", sidebar.Find(".relay-label").TextContent), Wait.Limit);
        Assert.Equal("127.0.0.1", sidebar.Find(".relay-sub-line").TextContent);
        settings.WaitForAssertion(
            () => Assert.Equal("Connecting to relay… · 127.0.0.1", settings.Find(".relay-label").TextContent),
            Wait.Limit);

        Assert.Null(alice.SaveSettings("Alice", "  "));

        Assert.Equal(RelayState.NotSet, alice.RelayState);
        Assert.Null(alice.RelayHost);
        sidebar.WaitForAssertion(
            () => Assert.Equal(
                "No relay — set one in Settings", sidebar.Find("button.relay-status").TextContent.Trim()),
            Wait.Limit);
        settings.WaitForAssertion(
            () => Assert.Equal("No relay — enter a URL above", settings.Find(".relay-label").TextContent),
            Wait.Limit);
    }

    // AC-6: the same URL saved again keeps the state; a poll raises Changed.
    [Fact]
    public async Task SameUrl_KeepsState_PollRaisesChanged()
    {
        VerdictApp alice = net.Open("Alice", 1);
        int changes = 0;
        alice.Changed += () => Interlocked.Increment(ref changes);

        await alice.PollOnceAsync(CancellationToken.None);
        Assert.True(Volatile.Read(ref changes) >= 1);
        Assert.Null(alice.SaveSettings("Alice B", net.RelayUrl.AbsoluteUri));

        Assert.Equal(RelayState.Connected, alice.RelayState);
        Assert.Equal(Network.Start, alice.LastContact);
    }

    // AC-6: the background poller sets the state too (Start, no PollOnceAsync).
    [Fact]
    public void BackgroundPoll_SetsConnected()
    {
        VerdictApp alice = net.Open("Alice", 1);
        IRenderedComponent<RelayStatus> sidebar = pages.Render<RelayStatus>(alice);

        alice.Start();

        sidebar.WaitForAssertion(
            () => Assert.Equal("Relay connected", sidebar.Find(".relay-label").TextContent), Wait.Limit);
        Assert.Equal(RelayState.Connected, alice.RelayState);
    }

    // AC-7: a relay answering 500 with markup: only the fixed texts are shown; the dot is aria-hidden.
    [Fact]
    public async Task RelayErrorBody_NeverShown()
    {
        using Solo solo = new();
        solo.Handler.Body = "<b>x</b> secret detail";
        Assert.Null(solo.App.SaveSettings("Solo", "http://localhost:5000/"));
        BunitContext context = pages.For(solo.App);
        context.Services.AddSingleton(new StartResult(solo.App, null));
        IRenderedComponent<App> cut = context.Render<App>();

        await solo.App.PollOnceAsync(CancellationToken.None);

        Assert.True(solo.Handler.Calls >= 1);
        Assert.Equal(RelayState.Offline, solo.App.RelayState);
        cut.WaitForAssertion(
            () => Assert.Equal("Relay offline · retrying", cut.Find(".relay-label").TextContent), Wait.Limit);
        Assert.Equal("No contact since start", cut.Find(".relay-sub-line").TextContent);
        Assert.Empty(cut.FindAll("b"));
        Assert.DoesNotContain("secret", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("500", cut.Find("nav").TextContent, StringComparison.Ordinal);
        Assert.All(cut.FindAll(".conn-dot"), dot => Assert.Equal("true", dot.GetAttribute("aria-hidden")));
        Assert.Empty(cut.FindAll(".relay-status[role]"));
    }

    // AC-4: the minute rule, rounded down.
    [Theory]
    [InlineData(0, "Last contact just now")]
    [InlineData(59, "Last contact just now")]
    [InlineData(60, "Last contact 1 min ago")]
    [InlineData(299, "Last contact 4 min ago")]
    [InlineData(3600, "Last contact 60 min ago")]
    public void Contact_WholeMinutesRoundedDown(int seconds, string expected)
    {
        Assert.Equal(expected, RelayStatus.Contact(Network.Start, Network.Start.AddSeconds(seconds)));
        Assert.Equal("No contact since start", RelayStatus.Contact(null, Network.Start));
    }

    private static ProposeDraft Draft(VerdictApp decider)
    {
        ProposeDraft draft = new() { Question = "Q?", Rule = DecisionRule.AllAgree };
        draft.Options[0].Title = "One";
        draft.Options[1].Title = "Two";
        draft.Deciders.Add(decider.OwnId);
        return draft;
    }
}
