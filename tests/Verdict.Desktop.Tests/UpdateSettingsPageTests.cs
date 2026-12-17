using AngleSharp.Dom;
using Bunit;
using Verdict.Core.Tests.Relay;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 716 (AC-10): the Updates section of the Settings page.</summary>
public sealed class UpdateSettingsPageTests : IDisposable
{
    private readonly FakeUpdateSources sources = new();
    private readonly Pages pages = new();
    private Solo? solo;

    public void Dispose()
    {
        pages.Dispose();
        solo?.Dispose();
    }

    [Theory]
    [InlineData("1.2.0+abc123", "Releases", "1.2.0")]
    [InlineData("1.3.0-develop.5+abc123", "Develop prereleases", "1.3.0-develop.5")]
    [InlineData("", "Releases", "development build")]
    public void Updates_SectionShowsTheChoicesAndTheVersion(string version, string build, string shown)
    {
        VerdictApp app = Open(version);

        IRenderedComponent<SettingsPage> cut = pages.Render<SettingsPage>(app);

        IElement section = cut.Find("section.updates");
        Assert.Equal("Updates", section.QuerySelector("h2")!.TextContent);
        IElement enabled = cut.Find("input.update-enabled");
        Assert.Equal("checkbox", enabled.GetAttribute("type"));
        Assert.True(enabled.HasAttribute("checked"));
        Assert.Contains("Update automatically", enabled.ParentElement!.TextContent);
        Assert.Equal(
            ["Same as this build (" + build + ")", "Releases", "Develop prereleases"],
            cut.FindAll("select.update-channel option").Select(option => option.TextContent));
        Assert.Equal(
            ["", "release", "develop"],
            cut.FindAll("select.update-channel option").Select(option => option.GetAttribute("value")));
        Assert.Equal(
            ["1 hour", "6 hours", "12 hours", "1 day", "7 days"],
            cut.FindAll("select.update-interval option").Select(option => option.TextContent));
        Assert.Equal(
            ["1", "6", "12", "24", "168"],
            cut.FindAll("select.update-interval option").Select(option => option.GetAttribute("value")));
        Assert.Single(cut.FindAll("button.update-save"));
        Assert.Equal("Version " + shown, cut.Find("span.app-version").TextContent);
        IElement last = cut.Find("span.update-last");
        Assert.Equal("status", last.GetAttribute("role"));
        Assert.Equal("No update check yet.", last.TextContent);
        Assert.Empty(cut.FindAll("span.update-message"));
    }

    [Fact]
    public void Updates_SaveShowsSavedAndStoresTheChoice()
    {
        VerdictApp app = Open("1.2.0");
        IRenderedComponent<SettingsPage> cut = pages.Render<SettingsPage>(app);

        cut.Find("input.update-enabled").Change(false);
        cut.Find("select.update-channel").Change("develop");
        cut.Find("select.update-interval").Change("168");
        cut.Find("button.update-save").Click();

        IElement message = cut.Find("span.update-message");
        Assert.Equal("Saved.", message.TextContent);
        Assert.Equal("status", message.GetAttribute("role"));
        UpdateSettings saved = new SettingsStore(solo!.Folder).Load().Updates;
        Assert.Equal((false, UpdateSettings.Develop, 168), (saved.Enabled, saved.Channel, saved.IntervalHours));
    }

    [Fact]
    public void Updates_RefusedIntervalShowsTheAlert()
    {
        VerdictApp app = Open("1.2.0");
        IRenderedComponent<SettingsPage> cut = pages.Render<SettingsPage>(app);

        cut.Find("select.update-interval").Change("0");
        cut.Find("button.update-save").Click();

        IElement message = cut.Find("span.update-message");
        Assert.Equal(VerdictApp.UpdateIntervalRefused, message.TextContent);
        Assert.Equal("alert", message.GetAttribute("role"));
        Assert.True(app.Updates.SameAs(UpdateSettings.Default));
    }

    [Fact]
    public void Updates_SavedIntervalOutsideTheChoicesIsListed()
    {
        VerdictApp app = Open("1.2.0");
        Assert.Null(app.SaveUpdateSettings(true, null, 48));

        IRenderedComponent<SettingsPage> cut = pages.Render<SettingsPage>(app);

        Assert.Equal(
            ["48 hours", "1 hour", "6 hours", "12 hours", "1 day", "7 days"],
            cut.FindAll("select.update-interval option").Select(option => option.TextContent));
    }

    [Fact]
    public void Updates_LastOutcomeReRendersWhenTheStatusChanges()
    {
        VerdictApp app = Open("1.2.0+abc123");
        IRenderedComponent<SettingsPage> cut = pages.Render<SettingsPage>(app);
        Assert.Equal("No update check yet.", cut.Find("span.update-last").TextContent);

        app.Start();
        Waits.Until(() => app.UpdateStatus.Last is not null, "the first update outcome");

        cut.WaitForAssertion(
            () => Assert.Equal(
                "Last check 3/2/2026 9:00 AM: no newer version",
                TestCulture.Plain(cut.Find("span.update-last").TextContent)),
            Wait.Limit);
    }

    private VerdictApp Open(string version)
    {
        solo = new Solo(sources.Make, version);
        return solo.App;
    }
}
