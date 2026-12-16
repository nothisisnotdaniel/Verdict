using System.Globalization;
using System.Text;
using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Verdict.Core.Identity;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 737: the Language section of Settings and the setting behind it (AC-5, AC-6), and the start error
/// in the system's language. Every wait is for a named state of the markup, bounded by Wait.Limit.</summary>
public sealed class LanguageSettingsTests : IDisposable
{
    private const string Version3 = "{\"version\":3,\"name\":\"Alice\",\"relayUrl\":null,"
        + "\"updates\":{\"enabled\":true,\"channel\":null,\"intervalHours\":24},\"appearance\":{\"theme\":\"dark\"}}";

    private readonly Pages pages = new();
    private readonly List<Solo> solos = [];

    public void Dispose()
    {
        pages.Dispose();
        foreach (Solo solo in solos)
        {
            solo.Dispose();
        }
    }

    // AC-6: Language follows Appearance as a radiogroup System / English / Deutsch, System checked on a new install;
    // the names English and Deutsch stay as they are in German.
    [Fact]
    public void Settings_LanguageSectionAfterAppearance()
    {
        Solo solo = New(TestCulture.English);
        IRenderedComponent<SettingsPage> cut = pages.Render<SettingsPage>(solo.App);

        IElement section = cut.FindAll("section")[1];
        Assert.Contains("language", section.ClassList);
        IElement heading = section.QuerySelector("h2")!;
        Assert.Equal(("Language", "language-heading"), (heading.TextContent, heading.Id));
        IElement group = section.QuerySelector(".segmented")!;
        Assert.Equal(("radiogroup", "language-heading"),
            (group.GetAttribute("role"), group.GetAttribute("aria-labelledby")));
        Assert.Equal(["System", "English", "Deutsch"], Labels(cut));
        Assert.Equal(["system"], Checked(cut));

        Assert.Null(solo.App.SetLanguage(VerdictSettings.LanguageGerman));
        cut.WaitForAssertion(() => Assert.Equal("Sprache", cut.Find("#language-heading").TextContent), Wait.Limit);
        Assert.Equal(["System", "English", "Deutsch"], Labels(cut));
        Assert.Equal(["de"], Checked(cut));
    }

    // AC-6: choosing Deutsch saves "language":"de" in version 4 and re-renders the sidebar and the page in German
    // without a restart; the choice survives a reopen.
    [Fact]
    public void ChooseDeutsch_SavesAndAppliesAtOnce()
    {
        Solo solo = New(TestCulture.English);
        BunitContext context = pages.For(solo.App);
        context.Services.AddSingleton(new StartResult(solo.App, null));
        IRenderedComponent<App> cut = context.Render<App>();
        Nav(cut, "Settings").Click();
        cut.WaitForAssertion(() => Assert.Equal("Settings", cut.Find("h1.page-title").TextContent), Wait.Limit);

        cut.Find("input.language-option[data-language=\"de\"]").Change("de");

        cut.WaitForAssertion(() => Assert.Contains("Einstellungen", NavLabels(cut)), Wait.Limit);
        Assert.Equal(["Eingang", "Gesendet", "Entwürfe", "Vorschlagen", "Kontakte", "Einstellungen"], NavLabels(cut));
        Assert.Equal("Einstellungen", cut.Find("h1.page-title").TextContent);
        Assert.Contains("Profil", cut.FindAll("section.card-section h2").Select(h => h.TextContent));
        string json = File.ReadAllText(SettingsPath(solo));
        Assert.Contains("\"version\": 4", json, StringComparison.Ordinal);
        Assert.Contains("\"language\": \"de\"", json, StringComparison.Ordinal);
        Assert.Equal(VerdictSettings.LanguageGerman, solo.App.Language);

        VerdictApp reopened = solo.Reopen();
        Assert.Equal(VerdictSettings.LanguageGerman, reopened.Language);
        IRenderedComponent<SettingsPage> again = pages.Render<SettingsPage>(reopened);
        Assert.Equal("Einstellungen", again.Find("h1.page-title").TextContent);
        Assert.Equal(["de"], Checked(again));
    }

    // AC-6: English on a German system shows English; System follows the system again.
    [Fact]
    public void English_OverridesAGermanSystem()
    {
        Solo solo = New(TestCulture.German);
        IRenderedComponent<SettingsPage> cut = pages.Render<SettingsPage>(solo.App);
        Assert.Equal("Einstellungen", cut.Find("h1.page-title").TextContent);

        cut.Find("input.language-option[data-language=\"en\"]").Change("en");
        cut.WaitForAssertion(() => Assert.Equal("Settings", cut.Find("h1.page-title").TextContent), Wait.Limit);
        Assert.Equal("en", solo.App.Texts.Culture.Name);

        cut.Find("input.language-option[data-language=\"system\"]").Change("system");
        cut.WaitForAssertion(() => Assert.Equal("Einstellungen", cut.Find("h1.page-title").TextContent), Wait.Limit);
        Assert.Equal("de-DE", solo.App.Texts.Culture.Name);
    }

    // AC-5: with System, a de-CH system shows German, a fr-FR system English.
    [Theory]
    [InlineData("de-CH", "Einstellungen")]
    [InlineData("fr-FR", "Settings")]
    public void System_FollowsTheSystemCulture(string culture, string title)
    {
        Solo solo = New(CultureInfo.GetCultureInfo(culture));

        IRenderedComponent<SettingsPage> cut = pages.Render<SettingsPage>(solo.App);

        Assert.Equal(VerdictSettings.LanguageSystem, solo.App.Language);
        Assert.Equal(title, cut.Find("h1.page-title").TextContent);
        Assert.Equal(culture, solo.App.Texts.Culture.Name);
    }

    // AC-6: a version 3 file loads as System, and the first save keeps it byte for byte as settings.v3.json.
    [Fact]
    public void Version3File_LoadsAsSystem_FirstSaveKeepsIt()
    {
        Solo solo = New(TestCulture.English);
        WriteOwnerOnly(SettingsPath(solo), Version3);
        VerdictApp app = solo.Reopen();
        Assert.Equal(VerdictSettings.LanguageSystem, app.Language);

        Assert.Null(app.SetLanguage(VerdictSettings.LanguageGerman));

        Assert.Equal(
            Encoding.UTF8.GetBytes(Version3),
            File.ReadAllBytes(Path.Combine(solo.Folder, SettingsStore.Version3FileName)));
        VerdictSettings saved = new SettingsStore(solo.Folder).Load();
        Assert.Equal(("Alice", "dark", "de"), (saved.Name, saved.Theme, saved.Language));
    }

    // AC-6: another language value refuses the file with its fixed text; SetLanguage refuses it too.
    [Fact]
    public void UnknownLanguage_RefusesTheFile()
    {
        Solo solo = New(TestCulture.English);
        WriteOwnerOnly(SettingsPath(solo), Version3.Replace("\"version\":3", "\"version\":4", StringComparison.Ordinal)
            .Replace("\"dark\"}}", "\"dark\"},\"language\":\"fr\"}", StringComparison.Ordinal));

        IdentityException refused = Assert.Throws<IdentityException>(() => new SettingsStore(solo.Folder).Load());

        Assert.Equal("The settings file is not valid.", refused.Message);
        Assert.Equal(VerdictApp.LanguageRefused, solo.App.SetLanguage("fr"));
        Assert.Equal(VerdictSettings.LanguageSystem, solo.App.Language);
    }

    // The start error shows its fixed text in the system's language (the setting is in the refused file).
    [Theory]
    [InlineData("de-DE", "Der Datenordner ist ein Link.")]
    [InlineData("en-US", "The data folder is a link.")]
    public void StartError_InTheSystemLanguage(string culture, string shown)
    {
        Solo solo = New(TestCulture.English);
        BunitContext context = pages.For(solo.App);
        context.Services.AddSingleton(
            new StartResult(null, "The data folder is a link.", CultureInfo.GetCultureInfo(culture)));

        IRenderedComponent<App> cut = context.Render<App>();

        Assert.Equal(shown, cut.Find("main.start-error p.error").TextContent);
    }

    private static List<string> Labels(IRenderedComponent<SettingsPage> cut)
    {
        return cut.FindAll("section.language label.seg-item span").Select(span => span.TextContent).ToList();
    }

    private static List<string> Checked(IRenderedComponent<SettingsPage> cut)
    {
        return cut.FindAll("input.language-option")
            .Where(input => input.HasAttribute("checked"))
            .Select(input => input.GetAttribute("data-language")!)
            .ToList();
    }

    private static List<string> NavLabels(IRenderedComponent<App> cut)
    {
        return cut.FindAll("nav.nav .nav-label").Select(label => label.TextContent).ToList();
    }

    private static IElement Nav(IRenderedComponent<App> cut, string label)
    {
        return cut.FindAll("nav.nav button").Single(button => button.QuerySelector(".nav-label")!.TextContent == label);
    }

    private static string SettingsPath(Solo solo)
    {
        return Path.Combine(solo.Folder, SettingsStore.FileName);
    }

    private static void WriteOwnerOnly(string path, string text)
    {
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes(text));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, Solo.OwnerFile);
        }
    }

    private Solo New(CultureInfo culture)
    {
        Solo solo = new(culture);
        solos.Add(solo);
        return solo;
    }
}
