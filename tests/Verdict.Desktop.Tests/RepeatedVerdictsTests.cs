using AngleSharp.Dom;
using Bunit;
using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Core.Relay;
using Verdict.Core.Tests.Identity;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 866 AC-2, AC-4, AC-8, AC-9: the Settings page's Repeated verdicts card: 0 and no last peer before any
/// repeat; an open page shows the new count and the last repeating peer's name (through <see cref="SafeText.OneLine"/>)
/// once a quiet repeat is polled, in English and German.</summary>
public sealed class RepeatedVerdictsTests : IDisposable
{
    private const string EveName = "<b>Eve</b>\nX";

    private readonly Network net = new();
    private readonly Pages pages = new();

    public void Dispose()
    {
        pages.Dispose();
        net.Dispose();
    }

    [Theory]
    [InlineData("en", "Repeated verdicts", "Last from <b>Eve</b> X")]
    [InlineData("de", "Wiederholte Voten", "Zuletzt von <b>Eve</b> X")]
    public async Task Settings_RepeatFromPeer_CardShowsCountAndName(string language, string label, string helper)
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp eve = net.Open("Eve", 4);
        InstanceKeys aliceKeys = Keys("Alice");
        InstanceKeys eveKeys = Keys("Eve");
        Assert.Null(alice.AddPeer(PeerCard.Format(eveKeys.Identity(EveName))));
        Assert.Null(eve.AddPeer(alice.OwnCard!));
        Assert.Null(alice.SetLanguage(language));
        ProposeDraft draft = new() { Question = "Which database?", Rule = DecisionRule.SingleOwner };
        draft.Options[0].Title = "SQLite";
        draft.Options[1].Title = "Postgres";
        draft.Deciders.Add(eve.OwnId);
        (string? key, string? error) = alice.Send(draft);
        Assert.Null(error);
        await Network.PollAsync(alice, eve);
        Assert.Null(eve.GiveVerdict(key!, "o1", null));
        await Network.PollAsync(eve, alice);
        Assert.Equal(RequestStatus.Decided, alice.Find(key!)!.Status);
        string id = alice.Find(key!)!.Id;

        IRenderedComponent<SettingsPage> cut = pages.Render<SettingsPage>(alice);
        IElement card = cut.Find(".metrics-grid > section.repeated-verdicts.metric-card");
        Assert.Equal(label, card.QuerySelector("h2.metric-label")!.TextContent);
        Assert.Equal("0", cut.Find("p.repeated-verdict-count.metric-value").TextContent);
        Assert.Empty(cut.FindAll("p.last-repeat-peer"));

        await PostVerdictAsync(eveKeys, aliceKeys, SignedVerdicts.Payload(id, 1, "o1", null));
        await alice.PollOnceAsync(CancellationToken.None);

        cut.WaitForAssertion(
            () => Assert.Equal("1", cut.Find("p.repeated-verdict-count").TextContent), Wait.Limit);
        IElement note = cut.Find("p.last-repeat-peer.helper-note");
        Assert.Equal(helper, note.TextContent);
        Assert.Equal(alice.Texts.Format("LastRepeatFrom", SafeText.OneLine(EveName)), note.TextContent);
        Assert.Empty(note.QuerySelectorAll("b"));
        Assert.DoesNotContain('\n', note.TextContent);
        Assert.Equal(0, alice.RefusedCount);
        Assert.Null(alice.LastRefusal);

        // A changed option is refused (counted, a fixed reason without the peer's name) and leaves the card as it is.
        await PostVerdictAsync(eveKeys, aliceKeys, SignedVerdicts.Payload(id, 1, "o2", null));
        await alice.PollOnceAsync(CancellationToken.None);

        cut.WaitForAssertion(() => Assert.Equal("1", cut.Find("p.refused-count").TextContent), Wait.Limit);
        Assert.Equal(RequestService.VerdictKnown, alice.LastRefusal);
        Assert.DoesNotContain("Eve", alice.LastRefusal, StringComparison.Ordinal);
        Assert.Equal("1", cut.Find("p.repeated-verdict-count").TextContent);
        Assert.Equal(helper, cut.Find("p.last-repeat-peer").TextContent);
    }

    private InstanceKeys Keys(string name)
    {
        return new KeyStore(Instances.Curve, new FixedRandomSource(99)).LoadOrCreate(net.FolderOf(name));
    }

    private async Task PostVerdictAsync(InstanceKeys from, InstanceKeys to, byte[] payload)
    {
        byte[] blob = Instances.Envelope.Seal(
            from, to.Identity("x"), SignedVerdicts.Kind, payload, new FixedRandomSource(41));
        RelayPostResult result = await net.ClientFor(from).PostAsync(to.SigningKey, blob, CancellationToken.None);
        Assert.NotNull(result.MessageId);
    }
}
