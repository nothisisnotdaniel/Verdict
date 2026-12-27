using System.Globalization;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Bunit;
using Verdict.Core.Identity;
using Verdict.Core.Tests;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 827: the file messages of Verdict.Identity (a file name plus an ending) in German (AC-3 to AC-6).
/// Nothing here waits except the page test, which waits for the page to show no "Loading…".</summary>
public sealed partial class IdentityMessagesTests : IDisposable
{
    private readonly Pages pages = new();
    private readonly Solo solo = new();

    public void Dispose()
    {
        pages.Dispose();
        solo.Dispose();
    }

    // AC-3: every file name with every ending is the German ending text with the German file name; both resx files
    // have the same keys and placeholders.
    [Fact]
    public void German_EveryNameWithEveryEnding()
    {
        Texts german = new(CultureInfo.GetCultureInfo("de"));
        Dictionary<string, string> de = LocalisationTests.Resx("Strings.de.resx");

        foreach ((string name, string nameKey) in Texts.IdentityFileNames)
        {
            foreach ((string ending, string endingKey) in Texts.IdentityEndings)
            {
                string expected = de[endingKey].Replace("{0}", de[nameKey], StringComparison.Ordinal);
                string shown = german.Fixed(name + " " + ending + ".")!;
                Assert.Equal(expected, shown);
                Assert.DoesNotContain(ending, shown, StringComparison.Ordinal);
            }
        }
    }

    [Theory]
    [InlineData("The theme file is a link.", "Die Designdatei ist ein Link.")]
    [InlineData("The settings file is not valid.", "Die Einstellungsdatei ist ungültig.")]
    [InlineData("A key file does not have 32 bytes.", "Eine Schlüsseldatei hat nicht 32 Bytes.")]
    [InlineData(
        "The request file copy could not be opened.", "Die Kopie der Anfragedatei konnte nicht geöffnet werden.")]
    [InlineData("The lock file is owned by another user.", "Die Sperrdatei gehört einem anderen Benutzer.")]
    public void German_Samples(string english, string expected)
    {
        Assert.Equal(expected, new Texts(CultureInfo.GetCultureInfo("de")).Fixed(english));
    }

    [Fact]
    public void ResourceFiles_HaveTheSameKeysAndPlaceholders()
    {
        Dictionary<string, string> en = LocalisationTests.Resx("Strings.resx");
        Dictionary<string, string> de = LocalisationTests.Resx("Strings.de.resx");
        Assert.Equal(en.Keys.Order(StringComparer.Ordinal), de.Keys.Order(StringComparer.Ordinal));
        foreach (string key in Texts.IdentityFileNames.Values.Concat(Texts.IdentityEndings.Values))
        {
            Assert.True(en.ContainsKey(key), key);
            Assert.Equal(
                Placeholder().Matches(en[key]).Select(m => m.Value).Order(StringComparer.Ordinal),
                Placeholder().Matches(de[key]).Select(m => m.Value).Order(StringComparer.Ordinal));
        }
    }

    // AC-4: English texts are unchanged; so are a peer's look-alike text and an unknown file name, in German too.
    [Theory]
    [InlineData("The theme file is a link.")]
    [InlineData("Anna is a link.")]
    [InlineData("The unknown file is a link.")]
    [InlineData("The theme file is a link")]
    [InlineData("The theme file is happy.")]
    [InlineData("The request file copy is a link. Extra.")]
    public void English_AndLookAlikes_Unchanged(string text)
    {
        Assert.Equal(text, new Texts(CultureInfo.GetCultureInfo("en")).Fixed(text));
        if (text != "The theme file is a link.")
        {
            Assert.Equal(text, new Texts(CultureInfo.GetCultureInfo("de")).Fixed(text));
        }
    }

    // AC-5: a pushed file that is a link shows German on the Settings page.
    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void SettingsPage_ShowsTheRefusalInGerman()
    {
        string target = Path.Combine(solo.Folder, "elsewhere.json");
        File.WriteAllBytes(target, [(byte)'{', (byte)'}']);
        File.SetUnixFileMode(target, Solo.OwnerFile);
        solo.EnsureIntake();
        File.CreateSymbolicLink(Path.Combine(solo.IntakePath, "a1.json"), target);
        Assert.Null(solo.App.SetLanguage(VerdictSettings.LanguageGerman));
        Assert.Equal(0, solo.App.TakeIntake());

        IRenderedComponent<SettingsPage> cut = pages.Render<SettingsPage>(solo.App);

        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading", cut.Markup, StringComparison.Ordinal), Wait.Limit);
        Assert.Equal("Die gesendete Datei ist ein Link.", cut.Find("p.last-intake-refusal").TextContent);
        Assert.DoesNotContain("is a link", cut.Markup, StringComparison.Ordinal);
    }

    // AC-6: every file name and ending in Identity's sources has a key, so a new one cannot stay English.
    [Fact]
    public void IdentitySources_NamesAndEndingsAllHaveKeys()
    {
        Regex names = NamePattern();
        Regex endings = EndingPattern();
        Dictionary<string, string> en = LocalisationTests.Resx("Strings.resx");
        string folder = Path.Combine(LocalisationTests.RepoRoot(), "src", "Verdict.Identity");
        HashSet<string> foundNames = [];
        HashSet<string> foundEndings = [];
        foreach (string file in Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories))
        {
            string separated = Path.DirectorySeparatorChar.ToString();
            if (file.Contains(separated + "obj" + separated, StringComparison.Ordinal)
                || file.Contains(separated + "bin" + separated, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (string line in File.ReadAllLines(file)
                .Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)))
            {
                foundNames.UnionWith(names.Matches(line).Select(m => m.Groups[1].Value));
                foundEndings.UnionWith(endings.Matches(line).Select(m => m.Groups["e"].Value));
            }
        }

        // The data folder has its own whole-sentence fixed texts (Fixed.resx).
        foundNames.Remove("The data folder");
        Assert.NotEmpty(foundNames);
        Assert.NotEmpty(foundEndings);
        Assert.All(foundNames, name =>
        {
            Assert.True(Texts.IdentityFileNames.TryGetValue(name, out string? key), name + ": no key");
            Assert.True(en.ContainsKey(key!), name + ": no resource");
        });
        Assert.All(foundEndings, ending =>
        {
            Assert.True(Texts.IdentityEndings.TryGetValue(ending, out string? key), ending + ": no key");
            Assert.True(en.ContainsKey(key!), ending + ": no resource");
        });
    }

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex("\"((?:The|A) [a-z ]+? (?:file|file copy|folder)|The folder)\"")]
    private static partial Regex NamePattern();

    // "what + \" ending.\"" or the whole literal of a key file; other whole sentences are Fixed.resx texts.
    [GeneratedRegex("(?:[Ww]hat\\s*\\+\\s*\"\\s(?<e>[^\"{}]+)|\"A key file (?<e>does not have 32 bytes))\\.\"")]
    private static partial Regex EndingPattern();
}
