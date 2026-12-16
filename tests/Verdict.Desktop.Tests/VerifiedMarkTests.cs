using AngleSharp.Dom;
using Bunit;
using Verdict.Core;

namespace Verdict.Desktop.Tests;

/// <summary>Job 720 AC-9, AC-10: the Verified mark next to verified peers' names on every page, never on Unverified
/// peers, the own instance or "Unknown peer"; and messages from Unverified peers are taken as before.</summary>
public sealed class VerifiedMarkTests : IDisposable
{
    private readonly Network net = new();
    private readonly Pages pages = new();

    public void Dispose()
    {
        pages.Dispose();
        net.Dispose();
    }

    [Fact]
    public async Task TheMarkIsOnlyOnVerifiedPeersAndUnverifiedPeersAreTakenAsBefore()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        VerdictApp carol = net.Open("Carol", 3);
        VerdictApp dave = net.Open("Dave", 4);
        foreach (VerdictApp peer in new[] { bob, carol, dave })
        {
            Assert.Null(alice.AddPeer(peer.OwnCard!));
            Assert.Null(peer.AddPeer(alice.OwnCard!));
        }

        // Bob and Carol know each other; Dave is an unknown peer to Bob.
        Assert.Null(bob.AddPeer(carol.OwnCard!));
        Assert.Null(carol.AddPeer(bob.OwnCard!));
        Assert.Null(bob.SetPeerVerified(alice.OwnId, true));
        Assert.Null(alice.SetPeerVerified(bob.OwnId, true));

        ProposeDraft draft = new() { Question = "Which database?", Rule = DecisionRule.ConsultThenOwner };
        draft.Options[0].Title = "SQLite";
        draft.Options[1].Title = "Postgres";
        draft.Deciders.Add(bob.OwnId);
        draft.Consulted.Add(carol.OwnId);
        draft.Consulted.Add(dave.OwnId);
        (string? key, string? error) = alice.Send(draft);
        Assert.Null(error);
        await Network.PollAsync(alice, bob, carol, dave);

        // AC-10: Carol and Dave take the request of Alice, whom they have not verified.
        Assert.Single(carol.Inbox);
        Assert.Single(dave.Inbox);
        Assert.Null(alice.Comment(key!, "Alice says"));
        Assert.Null(carol.Comment(key!, "Carol says"));
        Assert.Null(bob.Comment(key!, "Bob says"));
        await Network.PollAsync(carol, bob, alice, bob, carol, dave);

        // AC-10: Alice takes Carol's comment (Carol is Unverified at Alice); nothing is refused anywhere.
        Assert.Equal(3, alice.Find(key!)!.Comments.Count);
        Assert.All(new[] { alice, bob, carol, dave }, app => Assert.Equal(0, app.RefusedCount));
        string bobKey = Assert.Single(bob.Inbox).Key;

        // Bob's Inbox: the asker Alice is verified at Bob.
        IRenderedComponent<RequestList> inbox = pages.Render<RequestList>(bob, p => p.Add(x => x.Mine, false));
        inbox.WaitForAssertion(() => Assert.Single(inbox.FindAll("li.request")), Wait.Limit);
        Assert.Equal("Alice", inbox.Find(".asker").TextContent);
        AssertMark(Assert.Single(inbox.FindAll("li.request .verified")));

        // Bob's Request page: asker marked; participants Bob (me), Carol (Unverified) and Dave ("Unknown peer") not;
        // comment author Alice marked, Carol and Bob (me) not.
        IRenderedComponent<RequestPage> atBob = pages.Render<RequestPage>(bob, p => p.Add(x => x.Key, bobKey));
        atBob.WaitForAssertion(() => Assert.Equal(3, atBob.FindAll(".comment").Count), Wait.Limit);
        atBob.WaitForAssertion(() => Assert.Equal(3, atBob.FindAll("li.participant-chip").Count), Wait.Limit);
        AssertMark(Assert.Single(atBob.FindAll("p.asker .verified")));
        Assert.Equal("Proposed by Alice", atBob.Find("p.asker").TextContent.Replace("✓", "", StringComparison.Ordinal));
        Assert.Equal(
            ["Bob (me)", "Carol", "Unknown peer"],
            atBob.FindAll("li.participant-chip .chip-name").Select(cell => cell.TextContent));
        Assert.Empty(atBob.FindAll("li.participant-chip .verified"));
        Assert.Equal(["Alice:1", "Carol:0", "Bob:0"], Authors(atBob));

        // Bob's Peers page: Alice marked, Carol not.
        IRenderedComponent<PeersPage> peersAtBob = pages.Render<PeersPage>(bob);
        peersAtBob.WaitForAssertion(() => Assert.Equal(2, peersAtBob.FindAll("li.peer").Count), Wait.Limit);
        Assert.Equal(["Alice:1", "Carol:0"], peersAtBob.FindAll("li.peer").Select(
            row => row.QuerySelector(".name")!.TextContent + ":" + row.QuerySelectorAll(".verified").Length));
        AssertMark(peersAtBob.Find("li.peer .verified"));

        // Alice's Sent: Bob's row marked, Carol and Dave not.
        IRenderedComponent<RequestList> sent = pages.Render<RequestList>(alice, p => p.Add(x => x.Mine, true));
        sent.WaitForAssertion(() => Assert.Equal(3, sent.FindAll("tr.participant").Count), Wait.Limit);
        Assert.Equal(["Bob:1", "Carol:0", "Dave:0"], Rows(sent));

        // Alice's Request page: the own instance is never marked; Bob's comment is.
        IRenderedComponent<RequestPage> atAlice = pages.Render<RequestPage>(alice, p => p.Add(x => x.Key, key!));
        atAlice.WaitForAssertion(() => Assert.Equal(3, atAlice.FindAll(".comment").Count), Wait.Limit);
        atAlice.WaitForAssertion(() => Assert.Equal(3, atAlice.FindAll("li.participant-chip").Count), Wait.Limit);
        Assert.Empty(atAlice.FindAll("p.asker .verified"));
        Assert.Equal(["Bob:1", "Carol:0", "Dave:0"], Chips(atAlice));
        Assert.Equal(["Alice:0", "Carol:0", "Bob:1"], Authors(atAlice));
    }

    private static void AssertMark(IElement mark)
    {
        Assert.Equal("SPAN", mark.TagName);
        Assert.Equal("verified", mark.ClassName);
        Assert.Equal("img", mark.GetAttribute("role"));
        Assert.Equal("Verified peer", mark.GetAttribute("title"));
        Assert.Equal("Verified peer", mark.GetAttribute("aria-label"));
    }

    private static string[] Rows<T>(IRenderedComponent<T> cut)
        where T : Microsoft.AspNetCore.Components.IComponent
    {
        return cut.FindAll("tr.participant")
            .Select(row => row.QuerySelector("td.name .line")!.TextContent + ":"
                + row.QuerySelectorAll(".verified").Length)
            .ToArray();
    }

    private static string[] Chips(IRenderedComponent<RequestPage> cut)
    {
        return cut.FindAll("li.participant-chip")
            .Select(chip => chip.QuerySelector(".chip-name")!.TextContent + ":"
                + chip.QuerySelectorAll(".verified").Length)
            .ToArray();
    }

    private static string[] Authors(IRenderedComponent<RequestPage> cut)
    {
        return cut.FindAll(".comment")
            .Select(comment => comment.QuerySelector(".author")!.TextContent + ":"
                + comment.QuerySelectorAll(".verified").Length)
            .ToArray();
    }
}
