using System.Globalization;
using System.Text;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Verdict.Core;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 728: the Appearance section of Settings (AC-1, AC-2, AC-10 to AC-15) and how App applies the theme
/// (AC-3). verdictTheme is set up in strict JSInterop (Pages) and checked through its recorded invocations. Every
/// wait is for a named state of the markup or of the invocations, bounded by Wait.Limit.</summary>
public sealed class ThemeSettingsPageTests : IDisposable
{
    private static readonly string[] BuiltIns = ["Verdict", "System", "Light", "Dark", "Cream", "Dim Cream"];

    // Job 744: the label of each key's colour input, in the order of ThemeColours.Keys.
    private static readonly string[] EnglishLabels =
    [
        "Background", "Panels and hover", "Sidebar background", "Text", "Sidebar text", "To-do text (Context only)",
        "Secondary text and strong borders", "Lines and borders", "Focus glow", "Buttons, links and focus outline",
        "Text on buttons", "Selected row", "Badge background", "Badge text", "Errors and relay offline",
        "No relay set", "Status: Open", "Status: Waiting", "Status: Decided", "Status: Undecided",
        "Status: Escalated", "Status: Reminder", "Pro arguments", "Con arguments",
    ];

    private static readonly string[] GermanLabels =
    [
        "Hintergrund", "Flächen und Hover", "Hintergrund der Seitenleiste", "Text", "Text der Seitenleiste",
        "Aufgabentext (nur Context)", "Nebentext und kräftige Rahmen", "Linien und Rahmen", "Fokus-Schein",
        "Schaltflächen, Links und Fokusrahmen", "Text auf Schaltflächen", "Ausgewählte Zeile", "Badge-Hintergrund",
        "Badge-Text", "Fehler und Relay offline", "Kein Relay festgelegt", "Status: Offen", "Status: Wartet",
        "Status: Entschieden", "Status: Unentschieden", "Status: Eskaliert", "Status: Erinnerung", "Pro-Argumente",
        "Contra-Argumente",
    ];

    // Job 750: the frame (sidebar) set of a Cream base, where "Sidebar: " comes first, so no label says it again.
    private static readonly string[] EnglishSidebarLabels =
        [.. EnglishLabels.Select(label => label switch
        {
            "Sidebar background" => "Bar background",
            "Sidebar text" => "Navigation text",
            _ => label,
        })];

    private static readonly string[] GermanSidebarLabels =
        [.. GermanLabels.Select(label => label switch
        {
            "Hintergrund der Seitenleiste" => "Hintergrund der Leiste",
            "Text der Seitenleiste" => "Navigationstext",
            _ => label,
        })];

    private readonly Pages pages = new();
    private readonly Solo solo = new();

    public void Dispose()
    {
        pages.Dispose();
        solo.Dispose();
    }

    private string SettingsPath => Path.Combine(solo.Folder, SettingsStore.FileName);

    private string ThemesPath => Path.Combine(solo.Folder, ThemeStore.FolderName);

    // AC-1: Appearance follows Updates; its heading labels a group of aria-pressed buttons in order, Verdict pressed
    // with no settings file.
    [Fact]
    public void Appearance_FollowsUpdatesWithTheButtonsInOrder()
    {
        Assert.False(File.Exists(SettingsPath));
        Create("Zebra");
        Create("apple");
        solo.App.SetTheme("verdict");

        IRenderedComponent<SettingsPage> cut = Page();

        IElement section = cut.FindAll("section")[5];
        Assert.Contains("appearance", section.ClassList);
        IElement heading = section.QuerySelector("h2")!;
        Assert.Equal(("Appearance", "appearance-heading"), (heading.TextContent, heading.Id));
        IElement group = cut.Find("div.theme-choice");
        Assert.Equal(("group", "appearance-heading"),
            (group.GetAttribute("role"), group.GetAttribute("aria-labelledby")));
        Assert.Equal([.. BuiltIns, "apple", "Zebra"], Buttons(cut));
        Assert.Equal(["Verdict"], Pressed(cut));
    }

    // AC-1: a version 2 file shows Verdict pressed.
    [Fact]
    public void Appearance_Version2FileShowsVerdict()
    {
        WriteOwnerOnly(SettingsPath, "{\"version\":2,\"name\":\"Alice\",\"relayUrl\":null,"
            + "\"updates\":{\"enabled\":true,\"channel\":null,\"intervalHours\":24}}");
        solo.Reopen();

        IRenderedComponent<SettingsPage> cut = Page();

        Assert.Equal(["Verdict"], Pressed(cut));
    }

    // AC-2: a click saves the choice (version 4 since job 737, which adds the language), keeps the other settings, shows the status and raises Changed.
    [Theory]
    [InlineData("Dark", "dark")]
    [InlineData("Dim Cream", "preset:dim-cream")]
    [InlineData("System", "system")]
    public void Choose_SavesTheChoice(string name, string stored)
    {
        Assert.Null(solo.App.SaveSettings("Alice", "https://relay.example/"));
        int changed = 0;
        solo.App.Changed += () => Interlocked.Increment(ref changed);
        IRenderedComponent<SettingsPage> cut = Page();

        Option(cut, name).Click();

        cut.WaitForAssertion(() => Assert.Equal([name], Pressed(cut)), Wait.Limit);
        IElement message = cut.Find("p.theme-message");
        Assert.Equal(("Theme: " + name + ".", "status"), (message.TextContent, message.GetAttribute("role")));
        string json = File.ReadAllText(SettingsPath);
        Assert.Contains("\"version\": 4", json, StringComparison.Ordinal);
        Assert.Contains("\"theme\": \"" + stored + "\"", json, StringComparison.Ordinal);
        VerdictSettings saved = new SettingsStore(solo.Folder).Load();
        Assert.Equal(("Alice", "https://relay.example/", 24), (saved.Name, saved.RelayUrl, saved.Updates.IntervalHours));
        Assert.True(Volatile.Read(ref changed) > 0);
    }

    // AC-2: a failed save shows the fixed alert and keeps the old choice.
    [Fact]
    public void Choose_FailedSaveKeepsTheOldChoice()
    {
        IRenderedComponent<SettingsPage> cut = Page();
        if (File.Exists(SettingsPath))
        {
            File.Delete(SettingsPath);
        }

        Directory.CreateDirectory(SettingsPath);

        Option(cut, "Dark").Click();

        cut.WaitForAssertion(() => Assert.Equal("alert", cut.Find("p.theme-message").GetAttribute("role")),
            Wait.Limit);
        Assert.Equal(RequestService.SaveFailed, cut.Find("p.theme-message").TextContent);
        Assert.Equal(["Verdict"], Pressed(cut));
        Assert.Equal("verdict", solo.App.StoredTheme);
    }

    // AC-3: App applies Verdict (null) on its first render and the new maps after a change.
    [Fact]
    public void App_AppliesTheThemeOnFirstRenderAndAfterEachChange()
    {
        (BunitContext context, IRenderedComponent<App> cut) = RenderApp();
        cut.WaitForAssertion(() => Assert.Single(Applied(context)), Wait.Limit);
        Assert.Null(Applied(context)[0]);

        Nav(cut, "Settings").Click();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("div.theme-choice")), Wait.Limit);
        Option(cut, "Light").Click();

        cut.WaitForAssertion(() => Assert.Equal(2, Applied(context).Count), Wait.Limit);
        ThemeTokenMaps light = Assert.IsType<ThemeTokenMaps>(Applied(context)[1]);
        Assert.Equal(ThemeTokens.Table(ThemeSet.ContextLight), light.Light.Root);
        Assert.Equal(light.Light.Root, light.Dark.Root);
        Assert.Empty(light.Light.Sidebar);

        Option(cut, "Verdict").Click();
        cut.WaitForAssertion(() => Assert.Equal(3, Applied(context).Count), Wait.Limit);
        Assert.Null(Applied(context)[2]);
    }

    // AC-14: a chosen custom theme whose file is gone resolves to System: System is pressed and applied, while
    // settings.json keeps the stored value.
    [Fact]
    public void MissingChosenTheme_FallsBackToSystem()
    {
        Create("Ocean");
        Assert.Equal("custom:ocean", solo.App.StoredTheme);
        File.Delete(Path.Combine(ThemesPath, "ocean.json"));

        (BunitContext context, IRenderedComponent<App> cut) = RenderApp();
        cut.WaitForAssertion(() => Assert.Single(Applied(context)), Wait.Limit);
        ThemeTokenMaps system = Assert.IsType<ThemeTokenMaps>(Applied(context)[0]);
        Assert.Equal(ThemeTokens.Table(ThemeSet.ContextLight), system.Light.Root);
        Assert.Equal(ThemeTokens.Table(ThemeSet.ContextDark), system.Dark.Root);
        Nav(cut, "Settings").Click();

        cut.WaitForAssertion(() => Assert.Equal(["System"], Pressed(cut)), Wait.Limit);
        Assert.Contains("\"theme\": \"custom:ocean\"", File.ReadAllText(SettingsPath), StringComparison.Ordinal);
    }

    // AC-14: an unknown stored theme reads as System; a preset the app does not ship too.
    [Theory]
    [InlineData("sepia")]
    [InlineData("preset:midnight")]
    [InlineData("custom:../x")]
    public void UnknownStoredTheme_ReadsAsSystem(string stored)
    {
        WriteOwnerOnly(SettingsPath, "{\"version\":3,\"name\":\"Alice\",\"relayUrl\":null,"
            + "\"updates\":{\"enabled\":true,\"channel\":null,\"intervalHours\":24},"
            + "\"appearance\":{\"theme\":\"" + stored + "\"}}");
        solo.Reopen();

        IRenderedComponent<SettingsPage> cut = Page();

        Assert.Equal(["System"], Pressed(cut));
        Assert.Equal(stored, solo.App.StoredTheme);
    }

    // AC-14: clicking a theme whose file has gone shows the fixed text and saves nothing.
    [Fact]
    public void Choose_GoneThemeShowsItNoLongerExists()
    {
        Create("Ocean");
        solo.App.SetTheme("dark");
        IRenderedComponent<SettingsPage> cut = Page();
        File.Delete(Path.Combine(ThemesPath, "ocean.json"));

        Option(cut, "Ocean").Click();

        cut.WaitForAssertion(() => Assert.Equal(VerdictApp.ThemeGone, cut.Find("p.theme-message").TextContent),
            Wait.Limit);
        Assert.Equal("alert", cut.Find("p.theme-message").GetAttribute("role"));
        Assert.Equal("dark", solo.App.StoredTheme);
    }

    // AC-10: New theme… shows Start from (every theme, Verdict pressed) and a name field; a bad name is refused and
    // nothing is written before Save.
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void NewTheme_RefusesABadName(string name)
    {
        IRenderedComponent<SettingsPage> cut = Page();

        cut.Find("button.theme-new").Click();
        Assert.Equal(BuiltIns, cut.FindAll("div.theme-start button").Select(button => button.TextContent.Trim()));
        Assert.Equal(["Verdict"], cut.FindAll("div.theme-start button[aria-pressed=true]")
            .Select(button => button.TextContent.Trim()));
        cut.Find("input.theme-new-name").Change(name);
        cut.Find("button.theme-form-edit").Click();

        cut.WaitForState(() => cut.FindAll("p.theme-message").Count == 1, Wait.Limit);
        IElement message = cut.Find("p.theme-message");
        Assert.Equal((VerdictApp.ThemeNameInvalid, "alert"), (message.TextContent, message.GetAttribute("role")));
        Assert.Empty(cut.FindAll("div.theme-editor"));
        Assert.False(Directory.Exists(ThemesPath));
    }

    // AC-10, AC-11, AC-12: Start from Dark opens the editor at Dark's values; a change previews at once with the
    // resolved maps; low contrast is listed; Save writes only the changed key and chooses the new theme.
    [Fact]
    public void NewTheme_EditPreviewWarnAndSave()
    {
        BunitContext context = pages.For(solo.App);
        IRenderedComponent<SettingsPage> cut = context.Render<SettingsPage>();
        cut.Find("button.theme-new").Click();
        cut.Find("div.theme-start button[data-choice=dark]").Click();
        Assert.Equal("true", cut.Find("div.theme-start button[data-choice=dark]").GetAttribute("aria-pressed"));
        cut.Find("input.theme-new-name").Change("  Night  ");
        cut.Find("button.theme-form-edit").Click();

        cut.WaitForAssertion(
            () => Assert.Equal("Theme: Night", cut.Find("div.theme-editor h3").TextContent), Wait.Limit);
        Assert.Equal("Based on Dark.", cut.Find("p.theme-based").TextContent);
        IReadOnlyList<IElement> fields = cut.FindAll("label.theme-colour-field");
        Assert.Equal(ThemeColours.Keys, fields.Select(field => field.GetAttribute("data-key")));
        IReadOnlyDictionary<string, string> dark = ThemeTokens.BaseColours(ThemeBase.Dark, card: false);
        Assert.All(fields, field =>
        {
            IElement input = field.QuerySelector("input")!;
            Assert.Equal("color", input.GetAttribute("type"));
            Assert.Equal(dark[field.GetAttribute("data-key")!], input.GetAttribute("value"));
            Assert.False(string.IsNullOrWhiteSpace(field.TextContent));
        });
        Assert.False(Directory.Exists(ThemesPath));
        int before = Applied(context).Count;

        Field(cut, "accent").Input("#AA0000");
        Assert.Equal(before + 1, Applied(context).Count);
        ThemeTokenMaps preview = Assert.IsType<ThemeTokenMaps>(Applied(context)[^1]);
        Assert.Equal("#aa000040", preview.Light.Root["--accent-ring"]);
        Assert.Empty(cut.FindAll("p.theme-contrast"));

        Field(cut, "text").Input(dark["background"]);
        Assert.Equal("status", cut.Find("div.theme-warnings").GetAttribute("role"));
        Assert.Contains(cut.FindAll("p.theme-contrast"),
            warning => warning.TextContent.StartsWith("Warning: Low contrast: Text on Window 1.0:1", StringComparison.Ordinal));
        Assert.False(Directory.Exists(ThemesPath));

        cut.Find("button.theme-save").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Night"], Pressed(cut)), Wait.Limit);
        Assert.Equal("Saved theme Night.", cut.Find("p.theme-message").TextContent);
        Assert.Empty(cut.FindAll("div.theme-editor"));
        CustomTheme saved = new ThemeStore(solo.Folder, ThemeTokens.BaseColours).Read("night")!;
        Assert.Equal(
            new Dictionary<string, string> { ["text"] = dark["background"], ["accent"] = "#aa0000" },
            saved.Colours);
        Assert.Equal("custom:night", solo.App.StoredTheme);
    }

    // AC-11: a Cream theme edits both sets; a card change lands on :root, a frame change on the sidebar.
    [Fact]
    public void Editor_CreamHasCardAndSidebarColours()
    {
        BunitContext context = pages.For(solo.App);
        IRenderedComponent<SettingsPage> cut = context.Render<SettingsPage>();
        cut.Find("button.theme-new").Click();
        cut.Find("div.theme-start button[data-choice=\"preset:dim-cream\"]").Click();
        cut.Find("input.theme-new-name").Change("Mine");
        cut.Find("button.theme-form-edit").Click();

        cut.WaitForAssertion(
            () => Assert.Equal("Based on Cream.", cut.Find("p.theme-based").TextContent), Wait.Limit);
        Assert.Equal(2 * ThemeColours.Keys.Count, cut.FindAll("label.theme-colour-field").Count);
        IElement cardBackground = cut.Find("label.theme-card-field[data-key=background] input");
        Assert.Equal("#eee9df", cardBackground.GetAttribute("value"));
        Assert.StartsWith("Cards: ", cardBackground.ParentElement!.TextContent.Trim(), StringComparison.Ordinal);

        // Job 744, AC-4: the frame set says "Sidebar: ", the card set "Cards: ", and all 48 texts differ.
        // Job 750, AC-1, AC-2, AC-6: frame and sidebar-text of the frame set have their own words, in each language.
        Assert.Equal(EnglishSidebarLabels.Select(label => "Sidebar: " + label), LabelTexts(cut, card: false));
        Assert.Equal(("Sidebar: Bar background", "Sidebar: Navigation text"), SidebarPair(cut));
        Assert.Equal(EnglishLabels.Select(label => "Cards: " + label), LabelTexts(cut, card: true));
        Assert.Equal(2 * ThemeColours.Keys.Count,
            LabelTexts(cut, card: false).Concat(LabelTexts(cut, card: true)).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(ThemeColours.Keys,
            cut.FindAll("label.theme-card-field").Select(field => field.GetAttribute("data-key")));

        Assert.Null(solo.App.SetLanguage(VerdictSettings.LanguageGerman));
        cut.WaitForAssertion(
            () => Assert.Equal("Design: Mine", cut.Find("div.theme-editor h3").TextContent), Wait.Limit);
        Assert.Equal(GermanSidebarLabels.Select(label => "Seitenleiste: " + label), LabelTexts(cut, card: false));
        Assert.Equal(("Seitenleiste: Hintergrund der Leiste", "Seitenleiste: Navigationstext"), SidebarPair(cut));
        Assert.Equal(GermanLabels.Select(label => "Karten: " + label), LabelTexts(cut, card: true));
        Assert.Equal(2 * ThemeColours.Keys.Count,
            LabelTexts(cut, card: false).Concat(LabelTexts(cut, card: true)).Distinct(StringComparer.Ordinal).Count());
        Assert.Null(solo.App.SetLanguage(VerdictSettings.LanguageEnglish));
        cut.WaitForAssertion(
            () => Assert.Equal("Theme: Mine", cut.Find("div.theme-editor h3").TextContent), Wait.Limit);
        Assert.Equal(EnglishSidebarLabels.Select(label => "Sidebar: " + label), LabelTexts(cut, card: false));
        Assert.Equal(EnglishLabels.Select(label => "Cards: " + label), LabelTexts(cut, card: true));
        Assert.Equal(("Sidebar: Bar background", "Sidebar: Navigation text"), SidebarPair(cut));
        cardBackground = cut.Find("label.theme-card-field[data-key=background] input");

        cardBackground.Input("#fafafa");
        ThemeTokenMaps preview = Assert.IsType<ThemeTokenMaps>(Applied(context)[^1]);
        Assert.Equal("#fafafa", preview.Light.Root["--bg-window"]);
        Assert.Equal(ThemeTokens.Table(ThemeSet.CreamFrame)["--bg-window"], preview.Light.Sidebar["--bg-window"]);
    }

    // Job 758, AC-6: with the language German the contrast warnings of the open editor are German, in the
    // role=status container; a language change shows them in English at once, without reopening the editor.
    [Fact]
    public void Editor_WarningsFollowTheLanguage()
    {
        Assert.Null(solo.App.SetLanguage(VerdictSettings.LanguageGerman));
        IRenderedComponent<SettingsPage> cut = Page();
        cut.Find("button.theme-new").Click();
        cut.Find("div.theme-start button[data-choice=dark]").Click();
        cut.Find("input.theme-new-name").Change("Nacht");
        cut.Find("button.theme-form-edit").Click();
        cut.WaitForAssertion(
            () => Assert.Equal("Design: Nacht", cut.Find("div.theme-editor h3").TextContent), Wait.Limit);
        Assert.Empty(cut.FindAll("p.theme-contrast"));

        Field(cut, "text").Input(ThemeTokens.BaseColours(ThemeBase.Dark, card: false)["background"]);

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("p.theme-contrast")), Wait.Limit);
        Assert.Equal("status", cut.Find("div.theme-warnings").GetAttribute("role"));
        List<string> german = [.. cut.FindAll("p.theme-contrast").Select(warning => warning.TextContent)];
        Assert.Contains("Warnung: Geringer Kontrast: Text auf Fenster 1,0:1 (benötigt 4,5:1).", german);
        Assert.All(german, warning =>
        {
            Assert.StartsWith("Warnung: Geringer Kontrast", warning, StringComparison.Ordinal);
            Assert.DoesNotContain("Low", warning, StringComparison.Ordinal);
            Assert.DoesNotContain("needs", warning, StringComparison.Ordinal);
            Assert.DoesNotContain(" on ", warning, StringComparison.Ordinal);
        });

        Assert.Null(solo.App.SetLanguage(VerdictSettings.LanguageEnglish));

        cut.WaitForAssertion(
            () => Assert.StartsWith(
                "Warning: Low contrast", cut.FindAll("p.theme-contrast")[0].TextContent, StringComparison.Ordinal),
            Wait.Limit);
        List<string> english = [.. cut.FindAll("p.theme-contrast").Select(warning => warning.TextContent)];
        Assert.Contains(english,
            warning => warning.StartsWith("Warning: Low contrast: Text on Window 1.0:1", StringComparison.Ordinal));
        Assert.Equal(german.Count, english.Count);
        Assert.Equal("status", cut.Find("div.theme-warnings").GetAttribute("role"));
        Assert.Equal("Theme: Nacht", cut.Find("div.theme-editor h3").TextContent);

        Assert.Null(solo.App.SetLanguage(VerdictSettings.LanguageGerman));

        cut.WaitForAssertion(
            () => Assert.StartsWith(
                "Warnung:", cut.FindAll("p.theme-contrast")[0].TextContent, StringComparison.Ordinal),
            Wait.Limit);
        Assert.Equal(german, cut.FindAll("p.theme-contrast").Select(warning => warning.TextContent));
    }

    // Job 744, AC-1, AC-5, AC-6: in English each field is a label with one colour input and the text that says what
    // the colour changes, in key order and without a prefix on a base other than Cream; the inputs are a group
    // named by the editor heading.
    [Theory]
    [InlineData("verdict")]
    [InlineData("dark")]
    public void Editor_LabelsSayWhatEachColourChanges(string start)
    {
        Assert.Null(solo.App.SetLanguage(VerdictSettings.LanguageEnglish));
        IRenderedComponent<SettingsPage> cut = Page();
        cut.Find("button.theme-new").Click();
        cut.Find("div.theme-start button[data-choice=" + start + "]").Click();
        cut.Find("input.theme-new-name").Change("Mine");
        cut.Find("button.theme-form-edit").Click();

        cut.WaitForAssertion(
            () => Assert.Equal("Theme: Mine", cut.Find("div.theme-editor h3").TextContent), Wait.Limit);
        IReadOnlyList<IElement> fields = cut.FindAll("label.theme-colour-field");
        Assert.Equal(ThemeColours.Keys, fields.Select(field => field.GetAttribute("data-key")));
        Assert.Equal(EnglishLabels, LabelTexts(cut, card: false));
        Assert.Empty(cut.FindAll("label.theme-card-field"));
        Assert.All(fields, field =>
        {
            Assert.Equal("color", Assert.Single(field.QuerySelectorAll("input")).GetAttribute("type"));
            Assert.DoesNotContain("Sidebar: ", field.TextContent, StringComparison.Ordinal);
            Assert.DoesNotContain("Cards: ", field.TextContent, StringComparison.Ordinal);
        });

        IElement heading = cut.Find("h3.theme-editor-title");
        IElement group = cut.Find("div.theme-colours");
        Assert.False(string.IsNullOrWhiteSpace(heading.Id));
        Assert.Equal(("group", heading.Id), (group.GetAttribute("role"), group.GetAttribute("aria-labelledby")));
        Assert.Equal("-1", heading.GetAttribute("tabindex"));
        Assert.Equal(fields.Count, group.QuerySelectorAll("label.theme-colour-field").Length);
    }

    // Job 744, AC-2: in German the labels are German; a language change while the editor is open re-renders them and
    // keeps the edited colours.
    [Fact]
    public void Editor_LabelsFollowTheLanguageAndKeepTheColours()
    {
        Assert.Null(solo.App.SetLanguage(VerdictSettings.LanguageGerman));
        IRenderedComponent<SettingsPage> cut = Page();
        OpenEditor(cut, "Nacht");

        cut.WaitForAssertion(
            () => Assert.Equal("Design: Nacht", cut.Find("div.theme-editor h3").TextContent), Wait.Limit);
        Assert.Equal(GermanLabels, LabelTexts(cut, card: false));
        Assert.Equal(ThemeColours.Keys,
            cut.FindAll("label.theme-colour-field").Select(field => field.GetAttribute("data-key")));

        Field(cut, "accent").Input("#aa0000");
        Assert.Null(solo.App.SetLanguage(VerdictSettings.LanguageEnglish));

        cut.WaitForAssertion(
            () => Assert.Equal("Theme: Nacht", cut.Find("div.theme-editor h3").TextContent), Wait.Limit);
        Assert.Equal(EnglishLabels, LabelTexts(cut, card: false));
        Assert.Equal("#aa0000", Field(cut, "accent").GetAttribute("value"));
        Assert.Equal("Focus glow", cut.Find("label.theme-colour-field[data-key=accent]").TextContent.Trim());
    }

    // Job 744, AC-3: every key has a label of its own in both languages, through the lookup the page uses; none is
    // blank, the resource name or the old text made from the key, and no two keys share one.
    [Theory]
    [InlineData("en")]
    [InlineData("de-DE")]
    public void ColourLabel_EveryKeyHasItsOwnLabel(string culture)
    {
        Texts texts = new(CultureInfo.GetCultureInfo(culture));
        string[] expected = texts.German ? GermanLabels : EnglishLabels;
        Assert.Equal(ThemeColours.Keys.Count, expected.Length);

        List<string> labels = ThemeColours.Keys
            .Select(key => AppearanceSection.ColourLabel(texts, key, ThemeBase.Dark, card: false))
            .ToList();

        Assert.Equal(expected, labels);
        Assert.Equal(labels.Count, labels.Distinct(StringComparer.Ordinal).Count());
        for (int index = 0; index < labels.Count; index++)
        {
            string key = ThemeColours.Keys[index];
            Assert.False(string.IsNullOrWhiteSpace(labels[index]), key + ": blank");
            Assert.NotEqual("Colour-" + key, labels[index]);
        }

        Assert.DoesNotContain("Grey", labels);
        Assert.DoesNotContain("Tag bg", labels);
        Assert.DoesNotContain("Frame", labels);

        // Cream: both sets together are 48 distinct texts; every other base has no prefix.
        List<string> cream = [];
        foreach (bool card in new[] { false, true })
        {
            cream.AddRange(ThemeColours.Keys.Select(
                key => AppearanceSection.ColourLabel(texts, key, ThemeBase.Cream, card)));
        }

        Assert.Equal(2 * ThemeColours.Keys.Count, cream.Distinct(StringComparer.Ordinal).Count());
        Assert.All(Enum.GetValues<ThemeBase>().Where(theme => theme != ThemeBase.Cream), theme =>
            Assert.Equal(labels, ThemeColours.Keys.Select(
                key => AppearanceSection.ColourLabel(texts, key, theme, card: false))));
    }

    // Job 750, AC-4, AC-5: through the lookup the page uses, no label of any base, set and key says its group word
    // (the text before the first ": ") again after it; the 48 Cream labels are distinct, not blank and no resource
    // name; the Cream sets are the expected lists and every other base has the job 744 labels (AC-2, AC-3).
    [Theory]
    [InlineData("en")]
    [InlineData("de-DE")]
    public void ColourLabel_NoLabelRepeatsItsGroupWord(string culture)
    {
        Texts texts = new(CultureInfo.GetCultureInfo(culture));
        string[] plain = texts.German ? GermanLabels : EnglishLabels;
        string[] sidebar = texts.German ? GermanSidebarLabels : EnglishSidebarLabels;
        string sidebarPrefix = texts.German ? "Seitenleiste: " : "Sidebar: ";
        string cardsPrefix = texts.German ? "Karten: " : "Cards: ";

        Assert.All(Enum.GetValues<ThemeBase>(), theme =>
        {
            foreach (bool card in new[] { false, true })
            {
                Assert.All(ThemeColours.Keys, key =>
                {
                    string label = AppearanceSection.ColourLabel(texts, key, theme, card);
                    Assert.False(RepeatsGroupWord(label), theme + "/" + key + ": " + label);
                });
            }
        });

        List<string> frameSet = Labels(texts, ThemeBase.Cream, card: false);
        List<string> cardSet = Labels(texts, ThemeBase.Cream, card: true);
        Assert.Equal(sidebar.Select(label => sidebarPrefix + label), frameSet);
        Assert.Equal(plain.Select(label => cardsPrefix + label), cardSet);
        List<string> cream = [.. frameSet, .. cardSet];
        Assert.Equal(2 * ThemeColours.Keys.Count, cream.Distinct(StringComparer.Ordinal).Count());
        Assert.All(cream, label =>
        {
            Assert.False(string.IsNullOrWhiteSpace(label));
            Assert.DoesNotContain("Colour-", label, StringComparison.Ordinal);
        });
        Assert.All(Enum.GetValues<ThemeBase>().Where(theme => theme != ThemeBase.Cream), theme =>
            Assert.Equal(plain, Labels(texts, theme, card: false)));
    }

    // Job 750, AC-4: the check itself refuses the texts before this job and takes the new ones.
    [Theory]
    [InlineData("Sidebar: Sidebar background", true)]
    [InlineData("Sidebar: Sidebar text", true)]
    [InlineData("Seitenleiste: Hintergrund der Seitenleiste", true)]
    [InlineData("Seitenleiste: Text der seitenleiste", true)]
    [InlineData("Sidebar: Bar background", false)]
    [InlineData("Seitenleiste: Navigationstext", false)]
    [InlineData("Cards: Sidebar text", false)]
    [InlineData("Sidebar: Status: Open", false)]
    [InlineData("Status: Open", false)]
    [InlineData("Sidebar text", false)]
    public void RepeatsGroupWord_FindsTheGroupWordAfterThePrefix(string label, bool repeats)
    {
        Assert.Equal(repeats, RepeatsGroupWord(label));
    }

    // AC-12: Cancel writes nothing and re-applies the saved theme; so does leaving Settings while editing.
    [Fact]
    public void Editor_CancelAndLeavingReapplyTheSavedTheme()
    {
        solo.App.SetTheme("dark");
        (BunitContext context, IRenderedComponent<App> cut) = RenderApp();
        cut.WaitForAssertion(() => Assert.Single(Applied(context)), Wait.Limit);
        object? saved = Applied(context)[0];
        Nav(cut, "Settings").Click();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button.theme-new")), Wait.Limit);

        OpenEditor(cut, "Mine");
        Field(cut, "accent").Input("#00aa00");
        Assert.IsType<ThemeTokenMaps>(Applied(context)[^1]);
        int previewed = Applied(context).Count;
        cut.Find("button.theme-cancel").Click();

        cut.WaitForAssertion(() => Assert.Equal(previewed + 1, Applied(context).Count), Wait.Limit);
        Assert.Equivalent(saved, Applied(context)[^1]);
        Assert.Empty(cut.FindAll("div.theme-editor"));

        OpenEditor(cut, "Mine");
        Field(cut, "accent").Input("#0000aa");
        int left = Applied(context).Count;
        Nav(cut, "Inbox").Click();

        cut.WaitForAssertion(() => Assert.Equal(left + 1, Applied(context).Count), Wait.Limit);
        Assert.Equivalent(saved, Applied(context)[^1]);
        Assert.False(Directory.Exists(ThemesPath));
        Assert.Equal("dark", solo.App.StoredTheme);
    }

    // AC-11, AC-12: Edit opens a custom theme at its merged values; Save writes it again under its slug.
    [Fact]
    public void Edit_OpensACustomThemeAndSavesUnderItsSlug()
    {
        Create("Ocean", new Dictionary<string, string> { ["red"] = "#aa0000" });
        IRenderedComponent<SettingsPage> cut = Page();

        cut.Find("li.theme-row[data-slug=ocean] button.theme-edit").Click();

        cut.WaitForAssertion(
            () => Assert.Equal("Theme: Ocean", cut.Find("div.theme-editor h3").TextContent), Wait.Limit);
        Assert.Equal("Based on Dark.", cut.Find("p.theme-based").TextContent);
        Assert.Equal("#aa0000", Field(cut, "red").GetAttribute("value"));
        Field(cut, "yellow").Input("#bbbb00");
        cut.Find("button.theme-save").Click();

        cut.WaitForAssertion(() => Assert.Equal("Saved theme Ocean.", cut.Find("p.theme-message").TextContent),
            Wait.Limit);
        Assert.Equal(["ocean.json"], Directory.GetFiles(ThemesPath).Select(Path.GetFileName));
        CustomTheme saved = new ThemeStore(solo.Folder, ThemeTokens.BaseColours).Read("ocean")!;
        Assert.Equal(new Dictionary<string, string> { ["red"] = "#aa0000", ["yellow"] = "#bbbb00" }, saved.Colours);
    }

    // AC-13: Rename keeps the slug; Delete asks first, Cancel removes nothing, Delete removes only the file; presets
    // have no Edit, Rename or Delete.
    [Fact]
    public void RenameAndDelete_CustomThemesOnly()
    {
        Create("Ocean");
        Create("Forest");
        IRenderedComponent<SettingsPage> cut = Page();
        Assert.Equal(["forest", "ocean"], cut.FindAll("li.theme-row").Select(row => row.GetAttribute("data-slug")));

        cut.Find("li.theme-row[data-slug=ocean] button.theme-rename-start").Click();
        cut.Find("input.theme-rename-input").Change("Deep Sea");
        cut.Find("button.theme-rename-save").Click();

        cut.WaitForAssertion(
            () => Assert.Equal("Renamed theme to Deep Sea.", cut.Find("p.theme-message").TextContent), Wait.Limit);
        Assert.Equal("Deep Sea", new ThemeStore(solo.Folder, ThemeTokens.BaseColours).Read("ocean")!.Name);
        Assert.Contains("Deep Sea", Buttons(cut));

        cut.Find("li.theme-row[data-slug=forest] button.theme-delete").Click();
        Assert.Equal("Delete the theme Forest? Its file is removed.",
            Normalise(cut.Find("p.theme-confirm").TextContent));
        cut.Find("button.theme-delete-cancel").Click();
        Assert.True(File.Exists(Path.Combine(ThemesPath, "forest.json")));
        Assert.Empty(cut.FindAll("p.theme-confirm"));

        cut.Find("li.theme-row[data-slug=forest] button.theme-delete").Click();
        cut.Find("button.theme-delete-confirm").Click();

        cut.WaitForAssertion(
            () => Assert.Equal("Deleted theme Forest.", cut.Find("p.theme-message").TextContent), Wait.Limit);
        Assert.Equal(["ocean.json"], Directory.GetFiles(ThemesPath).Select(Path.GetFileName));
        Assert.Equal(["ocean"], cut.FindAll("li.theme-row").Select(row => row.GetAttribute("data-slug")));
        Assert.DoesNotContain("Forest", Buttons(cut));
        Assert.Empty(cut.FindAll("li.theme-row[data-slug=dim-cream]"));
        Assert.All(cut.FindAll("li.theme-row"), row => Assert.DoesNotContain("Dim Cream", row.TextContent,
            StringComparison.Ordinal));
    }

    // AC-15: a name with markup and bidi controls is cleaned to one line, shown as literal text, cut by CSS with the
    // full text in title.
    [Fact]
    public void ThemeNames_AreCleanedAndLiteral()
    {
        string evil = "‮<b>Evil</b>\nTheme";
        Create(evil);
        string shown = SafeText.OneLine(evil);
        IRenderedComponent<SettingsPage> cut = Page();

        IElement button = Option(cut, shown);
        Assert.Equal(shown, button.GetAttribute("title"));
        Assert.Equal("theme-line", button.QuerySelector("span")!.ClassName);
        IElement row = cut.Find("li.theme-row span.theme-name");
        Assert.Equal((shown, shown), (row.TextContent, row.GetAttribute("title")));
        Assert.Contains("theme-line", row.ClassList);
        Assert.Empty(cut.FindAll("section.appearance b"));
        Assert.DoesNotContain("‮", cut.Find("section.appearance").TextContent, StringComparison.Ordinal);
    }

    // Nits (review-ux 1, 2; review-ui 1): the theme buttons are off while the editor previews; the form, the editor,
    // the rename field and a delete confirm take keyboard focus; the confirm question wraps and only the name is cut.
    [Fact]
    public void Editor_LocksTheChoiceAndOpenedPartsTakeFocus()
    {
        Create("Ocean");
        BunitContext context = pages.For(solo.App);
        IRenderedComponent<SettingsPage> cut = context.Render<SettingsPage>();

        cut.Find("li.theme-row[data-slug=ocean] button.theme-rename-start").Click();
        cut.WaitForAssertion(() => Assert.Single(context.JSInterop.VerifyFocusAsyncInvoke(1)), Wait.Limit);
        cut.Find("button.theme-rename-cancel").Click();
        cut.Find("li.theme-row[data-slug=ocean] button.theme-delete").Click();
        cut.WaitForAssertion(() => Assert.Equal(2, context.JSInterop.VerifyFocusAsyncInvoke(2).Count), Wait.Limit);
        IElement confirm = cut.Find("p.theme-confirm");
        Assert.DoesNotContain("theme-line", confirm.ClassList);
        Assert.Equal(("Ocean", "Ocean"), (confirm.QuerySelector("span.theme-line")!.TextContent,
            confirm.QuerySelector("span.theme-line")!.GetAttribute("title")));
        cut.Find("button.theme-delete-cancel").Click();

        cut.Find("button.theme-new").Click();
        cut.WaitForAssertion(() => Assert.Equal(3, context.JSInterop.VerifyFocusAsyncInvoke(3).Count), Wait.Limit);
        Assert.All(cut.FindAll("div.theme-choice button"), button => Assert.False(button.HasAttribute("disabled")));
        cut.Find("input.theme-new-name").Change("Mine");
        cut.Find("button.theme-form-edit").Click();

        cut.WaitForAssertion(() => Assert.Equal(4, context.JSInterop.VerifyFocusAsyncInvoke(4).Count), Wait.Limit);
        Assert.Equal("-1", cut.Find("div.theme-editor h3").GetAttribute("tabindex"));
        Assert.Equal(cut.Find("h3.theme-editor-title").Id,
            cut.Find("div.theme-colours").GetAttribute("aria-labelledby"));
        Assert.All(cut.FindAll("div.theme-choice button"), button => Assert.True(button.HasAttribute("disabled")));
        cut.Find("button.theme-cancel").Click();
        Assert.All(cut.FindAll("div.theme-choice button"), button => Assert.False(button.HasAttribute("disabled")));
    }

    private static IReadOnlyList<string> Buttons(IRenderedComponent<SettingsPage> cut)
    {
        return cut.FindAll("div.theme-choice button").Select(button => button.TextContent).ToList();
    }

    private static IReadOnlyList<string> Pressed<T>(IRenderedComponent<T> cut)
        where T : IComponent
    {
        return cut.FindAll("div.theme-choice button[aria-pressed=true]").Select(button => button.TextContent).ToList();
    }

    private static IElement Option<T>(IRenderedComponent<T> cut, string name)
        where T : IComponent
    {
        return cut.FindAll("div.theme-choice button").Single(button => button.TextContent == name);
    }

    private static IElement Field<T>(IRenderedComponent<T> cut, string key)
        where T : IComponent
    {
        return cut.Find("label.theme-colour-field:not(.theme-card-field)[data-key=" + key + "] input");
    }

    private static IReadOnlyList<string> LabelTexts<T>(IRenderedComponent<T> cut, bool card)
        where T : IComponent
    {
        return cut.FindAll("label.theme-colour-field" + (card ? ".theme-card-field" : ":not(.theme-card-field)"))
            .Select(field => field.TextContent.Trim())
            .ToList();
    }

    // The frame-set labels of frame and sidebar-text (job 750, AC-1).
    private static (string Frame, string SidebarText) SidebarPair<T>(IRenderedComponent<T> cut)
        where T : IComponent
    {
        const string Field = "label.theme-colour-field:not(.theme-card-field)";
        return (cut.Find(Field + "[data-key=frame]").TextContent.Trim(),
            cut.Find(Field + "[data-key=sidebar-text]").TextContent.Trim());
    }

    private static List<string> Labels(Texts texts, ThemeBase theme, bool card)
    {
        return ThemeColours.Keys.Select(key => AppearanceSection.ColourLabel(texts, key, theme, card)).ToList();
    }

    // True when a label with ": " has the text before its first ": " again after it, ignoring case.
    private static bool RepeatsGroupWord(string label)
    {
        int split = label.IndexOf(": ", StringComparison.Ordinal);
        return split > 0
            && label[(split + 2)..].Contains(label[..split], StringComparison.OrdinalIgnoreCase);
    }

    private static IElement Nav<T>(IRenderedComponent<T> cut, string label)
        where T : IComponent
    {
        return cut.FindAll("nav button.nav-item").Single(item => item.TextContent.Contains(label,
            StringComparison.Ordinal));
    }

    private static List<object?> Applied(BunitContext context)
    {
        return context.JSInterop.Invocations
            .Where(invocation => invocation.Identifier == ThemeScript.Function)
            .Select(invocation => invocation.Arguments[0])
            .ToList();
    }

    private static void OpenEditor<T>(IRenderedComponent<T> cut, string name)
        where T : IComponent
    {
        cut.Find("button.theme-new").Click();
        cut.Find("input.theme-new-name").Change(name);
        cut.Find("button.theme-form-edit").Click();
    }

    private static string Normalise(string text)
    {
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static void WriteOwnerOnly(string path, string text)
    {
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes(text));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, Solo.OwnerFile);
        }
    }

    private void Create(string name, IReadOnlyDictionary<string, string>? overrides = null)
    {
        Dictionary<string, string> colours = new(ThemeTokens.BaseColours(ThemeBase.Dark, card: false));
        foreach ((string key, string value) in overrides ?? new Dictionary<string, string>())
        {
            colours[key] = value;
        }

        Assert.Null(solo.App.CreateTheme(name, ThemeBase.Dark, colours, colours, out _));
    }

    private IRenderedComponent<SettingsPage> Page()
    {
        return pages.Render<SettingsPage>(solo.App);
    }

    private (BunitContext Context, IRenderedComponent<App> Cut) RenderApp()
    {
        BunitContext context = pages.For(solo.App);
        context.Services.AddSingleton(new StartResult(solo.App, null));
        return (context, context.Render<App>());
    }
}
