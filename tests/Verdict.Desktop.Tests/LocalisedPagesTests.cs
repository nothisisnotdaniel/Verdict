using System.Text.RegularExpressions;
using System.Xml.Linq;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 737: every page in German (AC-4), peer text never translated and refusals in German (AC-7), and the
/// German counts on the pages (AC-8). A asks, B decides, C is consulted; all three use the language Deutsch. Every
/// wait is for a named state of the markup, bounded by Wait.Limit.</summary>
public sealed partial class LocalisedPagesTests : IDisposable
{
    private static readonly Dictionary<string, string> English = Resx("Strings.resx");
    private static readonly Dictionary<string, string> German = Resx("Strings.de.resx");

    private readonly Trio trio = new();
    private readonly Pages pages = new();

    public LocalisedPagesTests()
    {
        foreach (VerdictApp app in new[] { trio.A, trio.B, trio.C })
        {
            Assert.Null(app.SetLanguage(VerdictSettings.LanguageGerman));
        }
    }

    public void Dispose()
    {
        pages.Dispose();
        trio.Dispose();
    }

    // AC-4: the sidebar and every page show German titles and nav labels and none of their English texts.
    [Fact]
    public async Task EveryPage_InGerman()
    {
        string key = await trio.AskAsync();
        BunitContext context = pages.For(trio.B);
        context.Services.AddSingleton(new StartResult(trio.B, null));
        IRenderedComponent<App> cut = context.Render<App>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".request")), Wait.Limit);
        Assert.Equal(
            ["Eingang", "Gesendet", "Entwürfe", "Vorschlagen", "Kontakte", "Einstellungen"],
            cut.FindAll("nav.nav .nav-label").Select(label => label.TextContent));
        Assert.Equal("Seiten", cut.Find("nav.nav").GetAttribute("aria-label"));
        (string Nav, string Title, string File)[] visits =
        [
            ("Eingang", "Eingang", "RequestList.razor"),
            ("Gesendet", "Gesendet", "RequestList.razor"),
            ("Entwürfe", "Entwürfe", "DraftsPage.razor"),
            ("Vorschlagen", "Vorschlagen", "ProposePage.razor"),
            ("Kontakte", "Kontakte", "PeersPage.razor"),
            ("Einstellungen", "Einstellungen", "SettingsPage.razor"),
        ];
        foreach ((string nav, string title, string file) in visits)
        {
            StaleClick.Click(
                cut,
                () => cut.FindAll("nav.nav button")
                    .Single(button => button.TextContent.Contains(nav, StringComparison.Ordinal)));
            cut.WaitForAssertion(() => Assert.Equal(title, cut.Find("h1.page-title").TextContent), Wait.Limit);
            AssertNoEnglish(cut.Nodes, file, "Sidebar.razor", "RelayStatus.razor");
        }

        StaleClick.Click(cut, () => cut.FindAll("nav.nav button")[0]);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".request button.open")), Wait.Limit);
        StaleClick.Click(cut, () => cut.Find(".request button.open"));
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("article.request-detail")), Wait.Limit);
        Assert.Equal("Zurück", cut.Find("button.back").TextContent);
        Assert.Equal("Ihr Votum", cut.Find("section.verdict h2").TextContent);
        AssertNoEnglish(cut.Nodes, "RequestPage.razor", "ParticipantChips.razor", "Sidebar.razor");
        Assert.Equal(key, Trio.KeyAt(trio.B));
    }

    // AC-4, AC-8: the lists and the request show German statuses, rules and counts.
    [Fact]
    public async Task Lists_ShowGermanLabelsAndCounts()
    {
        string key = await trio.AskAsync();
        IRenderedComponent<RequestList> sent = pages.Render<RequestList>(trio.A, p => p.Add(x => x.Mine, true));
        IRenderedComponent<RequestList> inbox = pages.Render<RequestList>(trio.B, p => p.Add(x => x.Mine, false));
        IRenderedComponent<RequestPage> atA = pages.Render<RequestPage>(trio.A, p => p.Add(x => x.Key, key));

        sent.WaitForAssertion(() => Assert.Single(sent.FindAll(".request")), Wait.Limit);
        inbox.WaitForAssertion(() => Assert.Single(inbox.FindAll(".request")), Wait.Limit);
        atA.WaitForAssertion(() => Assert.NotNull(atA.Find("article.request-detail")), Wait.Limit);
        Assert.Equal("0 von 1 Entscheidern haben geantwortet", sent.Find(".details .answered").TextContent);
        Assert.Equal("Erst beraten, dann entscheiden", inbox.Find(".details .rule").TextContent);
        Assert.Equal("Offen", inbox.Find("span.status-pill").TextContent);
        Assert.Equal(
            ["Entscheider", "Konsultiert"],
            atA.FindAll(".participant-chip .chip-role").Select(role => role.TextContent));
        Assert.Contains("0 Kommentare", atA.FindAll(".chip-state.comments").Select(state => state.TextContent));
        Assert.Equal("Vorgeschlagen von Alice", atA.Find("span.asker").TextContent);
    }

    // Job 760, AC-7: the Propose preview's helper note is the German resx entry.
    [Fact]
    public void ProposePreviewNote_InGerman()
    {
        IRenderedComponent<ProposePage> cut = pages.Render<ProposePage>(trio.A);

        string shown = Assert.Single(cut.FindAll("aside.decider-preview p.helper-note.preview-note")).TextContent;

        Assert.Equal(Resx("Strings.de.resx")["DeciderPreviewNote"], shown);
        Assert.Equal(
            "Entscheider erhalten diese Anfrage Ende-zu-Ende-verschlüsselt und können kommentieren, "
            + "bevor sie ihr Votum abgeben.",
            shown);
        Assert.NotEqual(Resx("Strings.resx")["DeciderPreviewNote"], shown);
    }

    // AC-7: peer text that equals an English UI or fixed text renders unchanged in German.
    [Fact]
    public async Task PeerText_IsNeverTranslated()
    {
        ProposeDraft draft = trio.Draft();
        draft.Question = "Settings";
        draft.Context = "The name is blank.";
        draft.Options[0].Title = "Open";
        draft.Options[0].Pros = "Inbox";
        (string? key, string? error) = trio.A.Send(draft);
        Assert.Null(error);
        await Network.PollAsync(trio.A, trio.B, trio.C);
        string atB = Trio.KeyAt(trio.B);

        IRenderedComponent<RequestPage> cut = pages.Render<RequestPage>(trio.B, p => p.Add(x => x.Key, atB));

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("article.request-detail")), Wait.Limit);
        Assert.Equal("Settings", cut.Find("h1.question").TextContent);
        Assert.Equal("The name is blank.", cut.Find("div.context").TextContent);
        Assert.Equal("Open", cut.FindAll(".option h2.title")[0].TextContent);
        Assert.Equal("Inbox", cut.FindAll(".option li.pro .text")[0].TextContent);
        Assert.Equal("Offen", cut.Find("span.status-pill").TextContent);
        Assert.NotNull(key);
    }

    // AC-7: a refusal of AddPeer shows its fixed text in German.
    [Fact]
    public void AddPeerRefusal_InGerman()
    {
        string english = trio.C.AddPeer("not a card")!;
        Assert.NotNull(english);
        IRenderedComponent<PeersPage> cut = pages.Render<PeersPage>(trio.A);

        cut.Find("textarea.paste").Change("not a card");
        StaleClick.Click(cut, () => cut.Find("button.add"));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".error")), Wait.Limit);
        string shown = cut.Find(".error").TextContent;
        Assert.Equal(trio.A.Texts.Fixed(english), shown);
        Assert.NotEqual(english, shown);
        Assert.Equal(Resx("Fixed.de.resx")[english], shown);
    }

    // AC-7: a refusal of Send (a fixed VerdictApp text) shows in German: the page shows Texts.Fixed of the error.
    [Fact]
    public void SendRefusal_InGerman()
    {
        ProposeDraft draft = trio.Draft();
        draft.DraftKey = "gone";

        (string? key, string? error) = trio.A.Send(draft);

        Assert.Null(key);
        Assert.Equal(RequestService.DraftUnknown, error);
        string shown = trio.A.Texts.Fixed(error)!;
        Assert.Equal(Resx("Fixed.de.resx")[RequestService.DraftUnknown], shown);
        Assert.NotEqual(error, shown);
    }

    // AC-4: every English text of the files' keys that differs in German, without placeholders, is absent from the
    // rendered nodes (text and title, aria-label and placeholder).
    private static void AssertNoEnglish(INodeList nodes, params string[] files)
    {
        HashSet<string> english = new(StringComparer.Ordinal);
        foreach (string file in files)
        {
            string source = File.ReadAllText(Path.Combine(LocalisationTests.RepoRoot(), "src", "Verdict.Desktop", file));
            foreach (Match match in KeyPattern().Matches(source))
            {
                string key = match.Groups[1].Value;
                if (English.TryGetValue(key, out string? value) && value != German[key] && !value.Contains('{'))
                {
                    english.Add(value.Trim());
                }
            }
        }

        List<string> shown = [];
        foreach (IElement element in nodes.OfType<IElement>().SelectMany(Descendants))
        {
            shown.AddRange(element.ChildNodes.OfType<IText>().Select(text => text.Data.Trim()));
            shown.AddRange(new[] { "title", "aria-label", "placeholder" }
                .Select(element.GetAttribute)
                .OfType<string>());
        }

        Assert.DoesNotContain(shown, english.Contains);
    }

    private static IEnumerable<IElement> Descendants(IElement element)
    {
        yield return element;
        foreach (IElement child in element.Children.SelectMany(Descendants))
        {
            yield return child;
        }
    }

    private static Dictionary<string, string> Resx(string name)
    {
        XDocument document = XDocument.Load(
            Path.Combine(LocalisationTests.RepoRoot(), "src", "Verdict.Desktop", "Resources", name));
        return document.Root!.Elements("data").ToDictionary(
            data => (string)data.Attribute("name")!,
            data => (string)data.Element("value")!,
            StringComparer.Ordinal);
    }

    [GeneratedRegex(@"""([A-Z][A-Za-z0-9]*)""", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();
}
