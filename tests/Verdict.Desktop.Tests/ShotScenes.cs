using AngleSharp.Dom;
using Bunit;
using Verdict.Identity;
using Verdict.Core.Tests.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 741: every screen of docs/design/mockup.html, built in the app with the mockup's sample data, has
/// the mockup's parts (AC-3 to AC-9) and no DEMO control (AC-13); with <c>VERDICT_SHOTS</c> set each scene is also
/// written as a static HTML file for the screenshots (AC-10), and every page renders under each theme (AC-12).
/// Each scene has its own instances, relay, fake clock and temp folder.</summary>
public sealed class ShotScenes
{
    // AC-3, AC-9: the Inbox is one bordered list of rows; the dot marks only requests that wait for Bob's verdict.
    [Fact]
    public async Task Inbox_ListRowsPillsAndSidebar()
    {
        using Scene scene = await Scenes.InboxAsync();
        IRenderedComponent<App> cut = scene.Cut;

        IElement list = cut.Find("div.inbox-list");
        IReadOnlyList<IElement> rows = list.QuerySelectorAll(".inbox-row").ToList();
        Assert.Equal(
            [
                "Which database?",
                "Should we adopt end-to-end encrypted relay sync for mobile clients in Q3?",
                "Key rotation interval for relay peer cards",
                "ADR-004: ADR format and layout",
                "Fallback relay host when primary fails",
            ],
            rows.Select(row => row.QuerySelector(".inbox-row-title")!.TextContent.Trim()));
        Assert.Equal(
            [
                "status-pill status-open",
                "status-pill status-reminder",
                "status-pill status-waiting",
                "status-pill status-decided",
                "status-pill status-escalated",
            ],
            rows.Select(row => Assert.Single(row.QuerySelectorAll(".inbox-row-right .status-pill")).ClassName));
        Assert.Equal(
            ["Open", "Reminder", "Waiting", "Decided: Markdown in repo", "Escalated"],
            rows.Select(row => row.QuerySelector(".status-pill")!.TextContent.Trim()));
        Assert.Equal(
            [true, true, false, false, false], rows.Select(row => row.QuerySelector(".unread-dot") is not null));
        Assert.Equal(
            new[] { At(3, 2, 9, 0), At(3, 1, 16, 40), At(2, 28, 11, 15), At(2, 25, 14, 20), At(2, 20, 8, 5) },
            rows.Select(row => Shown(row.QuerySelector(".inbox-row-right time.timestamp")!)));
        IElement first = rows[0];
        Assert.Equal("Alice", first.QuerySelector(".inbox-row-sub .inline-identity .asker")!.TextContent.Trim());
        Assert.NotNull(first.QuerySelector(".inbox-row-sub .inline-identity .verified-icon"));
        Assert.Equal("Consult, then owner", first.QuerySelector(".inbox-row-sub .rule")!.TextContent.Trim());
        Assert.Null(rows[1].QuerySelector(".verified-icon"));

        // AC-9: the sidebar.
        IElement sidebar = cut.Find("aside.sidebar");
        Assert.Equal("Verdict", sidebar.QuerySelector(".sidebar-header .app-brand")!.TextContent.Trim());
        Assert.Equal("E2EE", sidebar.QuerySelector(".sidebar-header .e2ee-indicator")!.TextContent.Trim());
        IReadOnlyList<IElement> items = sidebar.QuerySelectorAll(".nav-list button.nav-item").ToList();
        Assert.Equal(
            ["Inbox", "Sent", "Drafts", "Propose", "Peers", "Settings"],
            items.Select(item => item.QuerySelector(".nav-item-label .nav-label")!.TextContent.Trim()));
        Assert.All(items, item => Assert.NotNull(item.QuerySelector(".nav-item-label svg.nav-icon")));
        Assert.Equal(
            ["2", "1", null, null, "2", null],
            items.Select(item => item.QuerySelector(".nav-badge")?.TextContent.Trim()));
        Assert.Equal("page", items[0].GetAttribute("aria-current"));
        Assert.Contains("active", items[0].ClassList);
        Assert.All(items.Skip(1), item => Assert.Null(item.GetAttribute("aria-current")));
        Assert.Equal("B", sidebar.QuerySelector(".sidebar-footer .user-avatar")!.TextContent.Trim());
        Assert.Equal("Bob", sidebar.QuerySelector(".sidebar-footer .user-name")!.TextContent.Trim());
        Assert.Equal("Relay connected", sidebar.QuerySelector(".sidebar-footer .relay-label")!.TextContent.Trim());
        Save("inbox", cut);
    }

    // AC-4: the open request, in the mockup's order of parts.
    [Fact]
    public async Task RequestOpen_HeaderOptionsChipsCommentsVerdict()
    {
        using Scene scene = await Scenes.RequestOpenAsync();
        IRenderedComponent<App> cut = scene.Cut;

        Assert.NotNull(cut.Find(".back-bar button.back"));
        IElement header = cut.Find("header.decision-header");
        Assert.Equal("Which database?", header.QuerySelector(".decision-title")!.TextContent.Trim());
        Assert.Equal("status-pill status-open", header.QuerySelector(".status-pill")!.ClassName);
        Assert.Equal(
            "Consult, then owner",
            header.QuerySelector(".decision-meta-strip .rule-chip")!.TextContent.Trim());
        Assert.Equal("Alice", header.QuerySelector(".decision-meta-strip .asker-name")!.TextContent.Trim());
        Assert.Equal("We outgrow files.\nPick one.", header.QuerySelector(".context-box")!.TextContent);
        Assert.Empty(cut.FindAll(".card-section"));

        IElement grid = cut.Find(".options-grid");
        Assert.Equal("radiogroup", grid.GetAttribute("role"));
        Assert.False(string.IsNullOrEmpty(grid.GetAttribute("aria-label")));
        IReadOnlyList<IElement> cards = grid.QuerySelectorAll("label.option-card.option-card-selectable").ToList();
        Assert.Equal(["SQLite", "Postgres"], cards.Select(card => card.QuerySelector(".option-name")!.TextContent));
        Assert.All(cards, card => Assert.NotNull(card.QuerySelector(".option-select-check")));
        Assert.All(cards, card => Assert.NotNull(card.QuerySelector("input[type=radio].option-radio")));
        Assert.All(cards, card => Assert.NotNull(card.QuerySelector(".pro-con-list")));
        Assert.DoesNotContain("selected", cards[0].ClassList);
        Assert.Contains("selected", cards[1].ClassList);
        Assert.Null(cards[0].QuerySelector(".badge-recommended"));
        Assert.Equal("Recommended", cards[1].QuerySelector(".badge-recommended")!.TextContent.Trim());
        Assert.Equal(
            ["small", "no server", "one writer"],
            cards[0].QuerySelectorAll(".pro-con-item .text").Select(text => text.TextContent));

        IElement people = cut.Find(".participants-section");
        Assert.Equal("0 of 1 deciders answered", people.QuerySelector(".progress-label")!.TextContent.Trim());
        Assert.NotNull(people.QuerySelector("progress.progress-track"));
        IReadOnlyList<IElement> chips = people.QuerySelectorAll(".participant-chip").ToList();
        Assert.Equal(2, chips.Count);
        Assert.Equal("B", chips[0].QuerySelector(".chip-avatar")!.TextContent.Trim());
        Assert.Equal("Bob (me)", chips[0].QuerySelector(".chip-name")!.TextContent.Trim());
        Assert.Equal("Decider", chips[0].QuerySelector(".chip-role")!.TextContent.Trim());
        Assert.NotNull(chips[0].QuerySelector(".chip-divider"));
        Assert.Equal("Waiting", chips[0].QuerySelector(".status-pill.status-waiting")!.TextContent.Trim());
        Assert.Equal("Carol", chips[1].QuerySelector(".chip-name")!.TextContent.Trim());
        Assert.Null(chips[1].QuerySelector(".status-pill"));

        IElement comments = cut.Find("section.comments");
        Assert.Equal(Scenes.CarolComment, comments.QuerySelector(".comment-list .comment-body")!.TextContent);
        Assert.NotNull(comments.QuerySelector(".comment-list + .comment-composer textarea.comment-text"));
        Assert.NotNull(cut.Find("section.verdict.verdict-box button.give-verdict"));
        AssertOrder(cut, ".options-grid", ".participants-section");
        AssertOrder(cut, ".participants-section", "section.comments");
        AssertOrder(cut, "section.comments", "section.verdict");
        Save("request-open", cut);
    }

    // AC-5: the decided request: the banner above the header, cards without radios, the chosen one marked.
    [Fact]
    public async Task RequestDecided_BannerAndChosenCard()
    {
        using Scene scene = await Scenes.RequestDecidedAsync();
        IRenderedComponent<App> cut = scene.Cut;

        IElement banner = cut.Find(".decided-banner");
        Assert.Equal(
            "Decided: Postgres",
            banner.QuerySelector(".decided-banner-main .decided-banner-title")!.TextContent.Trim());
        IElement meta = banner.QuerySelector(".decided-banner-meta")!;
        Assert.Equal("Bob", meta.QuerySelector(".decider-name")!.TextContent.Trim());
        Assert.NotNull(meta.QuerySelector(".verified-icon"));
        Assert.Equal(At(3, 2, 14, 15), Shown(meta.QuerySelector("time.decided-at")!));
        Assert.Contains(Scenes.BobReason, banner.QuerySelector(".decided-banner-reason")!.TextContent);
        Assert.Contains("btn", banner.QuerySelector("button.reopen")!.ClassList);
        AssertOrder(cut, ".decided-banner", "header.decision-header");

        Assert.Empty(cut.FindAll("input.option-radio"));
        Assert.Empty(cut.FindAll("label.option-card"));
        IReadOnlyList<IElement> cards = cut.FindAll("article.option-card").ToList();
        Assert.Equal(2, cards.Count);
        Assert.DoesNotContain("option-card-chosen", cards[0].ClassList);
        Assert.Null(cards[0].QuerySelector(".status-pill"));
        Assert.Contains("option-card-chosen", cards[1].ClassList);
        Assert.Equal("Chosen", cards[1].QuerySelector(".status-pill.status-decided")!.TextContent.Trim());
        Assert.Equal("1 of 1 deciders answered", cut.Find(".progress-label").TextContent.Trim());
        Assert.Contains("complete", cut.Find("progress.progress-track").ClassList);
        Save("request-decided", cut);
    }

    // AC-5: the chosen pill reads "Gewählt" in German.
    [Fact]
    public async Task RequestDecided_German_ChosenPill()
    {
        using Scene scene = await Scenes.RequestDecidedAsync();
        Assert.Null(scene.World.A.SetLanguage("de"));

        scene.Cut.WaitForAssertion(
            () => Assert.Equal(
                "Gewählt",
                scene.Cut.Find("article.option-card-chosen .status-pill.status-decided").TextContent.Trim()),
            Wait.Limit);
    }

    // AC-3: Sent is one card per request, with the people in a table.
    [Fact]
    public async Task Sent_CardsWithTable()
    {
        using Scene scene = await Scenes.SentAsync();
        IRenderedComponent<App> cut = scene.Cut;

        IElement item = Assert.Single(cut.FindAll("article.sent-item"));
        Assert.Equal("Which database?", item.QuerySelector(".sent-item-title")!.TextContent.Trim());
        Assert.Equal("status-pill status-open", item.QuerySelector(".sent-item-header .status-pill")!.ClassName);
        Assert.Equal(At(3, 2, 9, 0), Shown(item.QuerySelector("time.timestamp")!));
        IElement table = item.QuerySelector(".table-wrap table.data-table")!;
        IReadOnlyList<IElement> people = table.QuerySelectorAll("tbody tr").ToList();
        Assert.Equal(2, people.Count);
        Assert.Equal(
            ["Bob", "Decider", "delivered", "0", "Waiting"],
            people[0].QuerySelectorAll("td").Select(cell => cell.TextContent.Trim()));
        Assert.Equal(
            ["Carol", "Consulted", "delivered", "1", "—"],
            people[1].QuerySelectorAll("td").Select(cell => cell.TextContent.Trim()));
        Assert.All(people, person => Assert.NotNull(person.QuerySelector(".delivery-tag svg")));
        Assert.NotNull(people[0].QuerySelector(".status-pill.status-waiting"));
        Save("sent", cut);
    }

    // AC-3: Drafts without a draft is the empty state; with drafts it is the Inbox's list and rows.
    [Fact]
    public async Task Drafts_EmptyStateThenRows()
    {
        using (Scene empty = await Scenes.DraftsAsync())
        {
            Assert.NotNull(empty.Cut.Find(".empty-state .empty-state-icon"));
            Assert.False(string.IsNullOrWhiteSpace(empty.Cut.Find(".empty-state .empty-state-text").TextContent));
            Assert.Empty(empty.Cut.FindAll(".inbox-list"));
            Save("drafts", empty.Cut);
        }

        using Scene scene = await Scenes.TwoDraftsAsync();
        IReadOnlyList<IElement> rows = scene.Cut.FindAll("div.inbox-list .inbox-row.draft-row").ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.NotNull(row.QuerySelector(".inbox-row-main .inbox-row-title")));
        Assert.All(rows, row => Assert.NotNull(row.QuerySelector(".inbox-row-right button.open-draft.btn")));
        Assert.All(rows, row => Assert.NotNull(row.QuerySelector(".inbox-row-right button.discard-draft.btn")));
        Assert.All(rows, row => Assert.NotNull(row.QuerySelector(".inbox-row-right time.timestamp")));
        Save("extra-drafts", scene.Cut);
    }

    // AC-6: Propose is four step cards beside the decider preview.
    [Fact]
    public async Task Propose_StepsAndPreview()
    {
        using Scene scene = await Scenes.ProposeAsync();
        IRenderedComponent<App> cut = scene.Cut;

        IElement layout = cut.Find(".ask-layout");
        IReadOnlyList<IElement> steps = layout.QuerySelectorAll(".ask-form-column section.ask-step-card").ToList();
        Assert.Equal(
            ["1", "2", "3", "4"],
            steps.Select(step => step.QuerySelector(".step-number-badge")!.TextContent.Trim()));
        Assert.Equal(
            ["Question", "Options", "People", "Rules"],
            steps.Select(step => step.QuerySelector(".ask-step-title")!.TextContent.Trim()));
        IReadOnlyList<IElement> options = steps[1].QuerySelectorAll(".option-editor-block").ToList();
        Assert.Equal(2, options.Count);
        Assert.All(
            options, option => Assert.Equal(2, option.QuerySelectorAll(".option-pros-cons-grid textarea").Length));
        Assert.All(options, option => Assert.NotNull(option.QuerySelector("label.rec-toggle input.recommend")));
        IReadOnlyList<IElement> people = steps[2].QuerySelectorAll(".ask-person-row").ToList();
        Assert.Equal(3, people.Count);
        Assert.All(people, person => Assert.NotNull(person.QuerySelector(".ask-person-avatar")));
        Assert.All(people, person => Assert.Equal(3, person.QuerySelectorAll(".segmented-control .seg-item").Length));
        Assert.Equal(4, steps[3].QuerySelectorAll(".segmented-control.segmented-control-full .seg-item").Length);
        Assert.False(string.IsNullOrWhiteSpace(steps[3].QuerySelector(".rule-desc")!.TextContent));
        Assert.Equal(
            ["Deadline", "At the deadline", "Supersedes"],
            steps[3].QuerySelectorAll(".form-row .form-label").Select(label => label.TextContent.Trim()));
        IElement submit = layout.QuerySelector(".ask-submit-bar")!;
        Assert.False(string.IsNullOrWhiteSpace(submit.QuerySelector(".validation-reason")!.TextContent));
        Assert.True(submit.QuerySelector("button.send")!.HasAttribute("disabled"));

        IElement preview = layout.QuerySelector("aside.ask-preview-aside .preview-surface")!;
        IReadOnlyList<IElement> previewed = preview.QuerySelectorAll(".preview-option-item").ToList();
        Assert.Equal(
            ["SQLite", "Postgres"],
            previewed.Select(item => item.QuerySelector(".preview-option-name")!.TextContent));
        Assert.Contains("preview-option-item-rec", previewed[1].ClassList);
        // Job 760: pros and cons on one line each, and the helper note under the surface, as the mockup's view E.
        Assert.Equal(
            ["+ small, no server", "\u2212 one writer"],
            previewed[0].QuerySelectorAll(".preview-pro-con").Select(line => line.TextContent));
        Assert.Equal(
            ["+ many writers", "\u2212 a server to run"],
            previewed[1].QuerySelectorAll(".preview-pro-con").Select(line => line.TextContent));
        IElement note = Assert.Single(layout.QuerySelectorAll("aside.ask-preview-aside > p.helper-note.preview-note"));
        Assert.Equal(
            "Deciders get this request end-to-end encrypted and can comment before recording a verdict.",
            note.TextContent);
        Assert.Contains("preview-surface", note.PreviousElementSibling!.ClassList);
        Save("propose", cut);
    }

    // AC-7: Peers is two cards and the peer list; the compare step opens inside its row.
    [Fact]
    public async Task Peers_CardsListAndInlineCompare()
    {
        using (Scene scene = await Scenes.PeersAsync(comparing: false))
        {
            IRenderedComponent<App> cut = scene.Cut;
            IReadOnlyList<IElement> cards = cut.FindAll("section.card.peer-section").ToList();
            Assert.Equal(2, cards.Count);
            Assert.Equal("Your card", cards[0].QuerySelector(".peer-section-label")!.TextContent.Trim());
            Assert.Equal("A", cards[0].QuerySelector(".peer-avatar")!.TextContent.Trim());
            Assert.Equal("Alice", cards[0].QuerySelector(".own-name")!.TextContent.Trim());
            Assert.Equal(scene.World.A.OwnFingerprint, cards[0].QuerySelector(".peer-fingerprint-code")!.TextContent);
            Assert.NotNull(cards[0].QuerySelector("button.copy.btn"));
            Assert.Equal(scene.World.A.OwnCard, cards[0].QuerySelector("textarea.textarea-mono")!.TextContent);
            Assert.Equal("Add a peer", cards[1].QuerySelector(".peer-section-label")!.TextContent.Trim());
            Assert.NotNull(cards[1].QuerySelector("textarea.paste.textarea-mono"));

            IReadOnlyList<IElement> peers = cut.FindAll("ul.peer-list li.peer-list-item").ToList();
            Assert.Equal(["Bob", "Carol"], peers.Select(peer => peer.QuerySelector(".name")!.TextContent.Trim()));
            Assert.All(peers, peer => Assert.NotNull(peer.QuerySelector(".peer-avatar")));
            Assert.All(peers, peer => Assert.NotNull(peer.QuerySelector(".peer-name-stack .peer-fingerprint-code")));
            Assert.Equal("Verified", peers[0].QuerySelector(".status-pill.status-decided")!.TextContent.Trim());
            Assert.NotNull(peers[0].QuerySelector(".verified-icon"));
            Assert.Equal("Unverified", peers[1].QuerySelector(".status-pill.status-waiting")!.TextContent.Trim());
            Assert.NotNull(peers[1].QuerySelector("button.verify.btn"));
            Save("peers", cut);
        }

        using Scene comparing = await Scenes.PeersAsync(comparing: true);
        IElement compare = Assert.Single(comparing.Cut.FindAll("li.peer-list-item .compare"));
        Assert.Equal("-1", compare.GetAttribute("tabindex"));
        IReadOnlyList<IElement> boxes = compare.QuerySelectorAll(".fingerprint-box").ToList();
        Assert.Equal(2, boxes.Count);
        Assert.Equal(
            [comparing.World.A.OwnFingerprint, comparing.World.C.OwnFingerprint],
            boxes.Select(box => box.QuerySelector(".fingerprint-large")!.TextContent));
        Assert.NotNull(compare.QuerySelector("button.cancel"));
        Assert.NotNull(compare.QuerySelector("button.confirm"));
        Save("extra-peers", comparing.Cut);
    }

    // AC-8: Settings in the mockup's order: profile and relay, the two counters, Updates, Appearance, Language.
    [Fact]
    public async Task Settings_GroupsInOrder()
    {
        using Scene scene = await Scenes.SettingsAsync();
        IRenderedComponent<App> cut = scene.Cut;

        IReadOnlyList<IElement> blocks =
            cut.FindAll(".page-body > .settings-group, .page-body > .metrics-grid").ToList();
        Assert.Equal(5, blocks.Count);
        IElement profile = blocks[0];
        Assert.Contains("form-stack", profile.ClassList);
        Assert.Equal(
            ["Name", "Relay URL"],
            profile.QuerySelectorAll(".form-row > label.form-label").Select(label => label.TextContent.Trim()));
        Assert.Equal("Bob", profile.QuerySelector(".form-row input.name")!.GetAttribute("value"));
        Assert.NotNull(profile.QuerySelector("input.relay + .relay-field-meta .relay-inline-status"));
        Assert.NotNull(profile.QuerySelector("button.save.btn.btn-primary"));
        Assert.Contains("metrics-grid", blocks[1].ClassList);
        IReadOnlyList<IElement> metrics = blocks[1].QuerySelectorAll(".metric-card").ToList();
        Assert.Equal(
            ["Refused messages", "Refused pushed questions", "Repeated verdicts"],
            metrics.Select(metric => metric.QuerySelector(".metric-label")!.TextContent.Trim()));
        Assert.Equal(
            ["0", "0", "0"],
            metrics.Select(metric => metric.QuerySelector(".metric-value")!.TextContent.Trim()));
        Assert.Contains("updates", blocks[2].ClassList);
        Assert.Contains("appearance", blocks[3].ClassList);
        Assert.Contains("language", blocks[4].ClassList);
        Assert.NotEmpty(blocks[3].QuerySelectorAll(".segmented-control .seg-item"));
        Assert.NotEmpty(blocks[4].QuerySelectorAll(".segmented-control .seg-item"));
        Assert.Empty(cut.FindAll(".card-section"));
        Save("settings", cut);
    }

    // AC-13: no scene renders one of the mockup's DEMO controls.
    [Theory]
    [MemberData(nameof(SceneNames))]
    public async Task Scene_HasNoDemoControl(string name)
    {
        using Scene scene = await Scenes.BuildAsync(name);

        Assert.DoesNotContain("demo", scene.Cut.Markup, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("canvas", scene.Cut.Markup, StringComparison.OrdinalIgnoreCase);
    }

    // AC-12: every page renders under each built-in theme and under a custom one.
    [Theory]
    [InlineData("verdict")]
    [InlineData("system")]
    [InlineData("light")]
    [InlineData("dark")]
    [InlineData("cream")]
    [InlineData("preset:dim-cream")]
    [InlineData("custom")]
    public async Task EveryPage_RendersUnderTheme(string choice)
    {
        using Scene scene = await Scenes.AliceAsync(decided: true);
        VerdictApp app = scene.World.A;
        if (choice == "custom")
        {
            Dictionary<string, string> none = new(StringComparer.Ordinal);
            Assert.Null(app.CreateTheme("Mine", ThemeBase.Dark, none, none, out string? created));
            choice = created!;
        }

        Assert.Null(app.SetTheme(choice));
        IRenderedComponent<App> cut = scene.Cut;

        Scenes.Show(cut, 0, ".inbox-row");
        Scenes.Show(cut, 1, "article.sent-item");
        Scenes.Show(cut, 2, ".empty-state");
        Scenes.Show(cut, 3, ".ask-step-card");
        Scenes.Show(cut, 4, "li.peer-list-item");
        Scenes.Show(cut, 5, "section.appearance");
        Assert.Equal("true", cut.Find($"button.theme-option[data-choice='{choice}']").GetAttribute("aria-pressed"));
        Scenes.Show(cut, 1, "article.sent-item");
        cut.FindAll("article.sent-item button.open")[0].Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("article.request-detail")), Wait.Limit);
    }

    // AC-10: a scene is written as <name>.html beside a copy of app.css only when a folder is named.
    [Fact]
    public void ShotFiles_WriteOnlyWithFolder()
    {
        using TempFolder temp = new();
        string folder = Path.Combine(temp.Path, "shots");
        string markup = "<div class=\"shell\"><textarea value=\"a &amp; b\"></textarea>"
            + "<select value=\"2\"><option value=\"1\">one</option><option value=\"2\">two</option></select></div>";

        Assert.False(ShotFiles.Write(null, "inbox", markup, "body { }"));
        Assert.False(Directory.Exists(folder));

        Assert.True(ShotFiles.Write(folder, "inbox", markup, "body { }"));
        Assert.Equal(
            ["app.css", "inbox.html"],
            Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal("body { }", File.ReadAllText(Path.Combine(folder, "app.css")));
        string html = File.ReadAllText(Path.Combine(folder, "inbox.html"));
        Assert.StartsWith("<!DOCTYPE html>", html, StringComparison.Ordinal);
        Assert.Contains("<link href=\"app.css\" rel=\"stylesheet\">", html, StringComparison.Ordinal);
        Assert.Contains("<textarea>a &amp; b</textarea>", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"2\" selected=\"\">two</option>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
    }

    public static TheoryData<string> SceneNames()
    {
        TheoryData<string> names = [];
        foreach (string name in Scenes.Paired.Concat(Scenes.Extras))
        {
            names.Add(name);
        }

        return names;
    }

    // A time of 2026 as the pages show it (en-US, the scenes' clock is UTC).
    private static string At(int month, int day, int hour, int minute)
    {
        return TestCulture.Date(new DateTimeOffset(2026, month, day, hour, minute, 0, TimeSpan.Zero));
    }

    private static string Shown(IElement time)
    {
        return TestCulture.Plain(time.TextContent.Trim());
    }

    // The first element matching <paramref name="first"/> comes before the first one matching the other.
    private static void AssertOrder(IRenderedComponent<App> cut, string first, string second)
    {
        List<IElement> all = cut.FindAll("*").ToList();
        int at = all.FindIndex(element => element.Matches(first));
        Assert.InRange(at, 0, all.Count - 1);
        Assert.InRange(all.FindIndex(element => element.Matches(second)), at + 1, all.Count - 1);
    }

    private static string Css()
    {
        return Verdict.Core.Tests.RepoFiles.ReadText("src", "Verdict.Desktop", "wwwroot", "app.css");
    }

    private static void Save(string name, IRenderedComponent<App> cut)
    {
        ShotFiles.Write(ShotFiles.Folder(), name, cut.Markup, Css());
    }
}
