using System.Text.RegularExpressions;

namespace Verdict.Desktop.Tests;

/// <summary>Job 971: German texts address the user formally (Sie) or not at all, never with du (decision record 003).
/// The tests read the resource files from the repository; nothing here waits.</summary>
public sealed partial class GermanAddressTests
{
    // The informal forms: the du and ihr-plural pronouns and possessives, and the du imperatives a UI text would use.
    // Whole words, case-sensitive, so the formal Sie, Ihr and Ihnen and the verb forms that end in -en
    // (einfügen, Versuchen) never match.
    private static readonly HashSet<string> InformalWords = new(StringComparer.Ordinal)
    {
        "du", "Du", "dich", "Dich", "dir", "Dir",
        "dein", "Dein", "deine", "Deine", "deinen", "Deinen", "deinem", "Deinem", "deiner", "Deiner",
        "deines", "Deines", "euch", "Euch", "euer", "Euer", "eure", "Eure", "euren", "Euren", "eurem", "Eurem",
        "eurer", "Eurer", "eures", "Eures",
        "Versuche", "versuche", "Füge", "füge", "Prüfe", "prüfe", "Wähle", "wähle", "Gib", "gib", "Klicke",
        "klicke", "Öffne", "öffne", "Lege", "lege", "Trage", "trage", "Kopiere", "kopiere", "Vergleiche",
        "vergleiche", "Speichere", "speichere", "Bestätige", "bestätige", "Starte", "starte", "Warte", "warte",
        "Nimm", "nimm", "Sieh", "sieh", "Lies", "lies", "Sende", "sende", "Gehe", "gehe", "Stelle", "stelle",
        "Schließe", "schließe", "Melde", "melde", "Ändere", "ändere", "Lösche", "lösche", "Entferne", "entferne",
    };

    // AC-6: the sample values the rule must flag, each with the word it reports; the two old informal texts of job
    // 971 are among them.
    public static TheoryData<string, string> InformalSamples => new()
    {
        { "Versuche es noch einmal.", "Versuche" },
        { "Füge … ein.", "Füge" },
        { "Öffnen Sie dein Konto.", "dein" },
        { "Du kannst das später ändern.", "Du" },
        { "Das Relay hat die Einladung abgelehnt. Versuche es später noch einmal.", "Versuche" },
        { "Füge eine Kontaktkarte oder einen Einladungscode ein.", "Füge" },
    };

    // AC-6: values the rule must pass: formal or address-free.
    [Theory]
    [InlineData("Bitte versuchen Sie es erneut.")]
    [InlineData("Kontaktkarte einfügen.")]
    [InlineData("Einfügen")]
    [InlineData("Legen Sie Ihren Namen fest, bevor Sie eine Einladung annehmen.")]
    [InlineData("{0} ist auch für Gruppe oder andere lesbar.")]
    public void InformalWords_PassesFormalText(string text)
    {
        Assert.Empty(InformalIn(text));
    }

    [Theory]
    [MemberData(nameof(InformalSamples))]
    public void InformalWords_FlagsInformalText(string text, string word)
    {
        Assert.Contains(word, InformalIn(text));
    }

    // AC-2, AC-7: no value of either German resource file uses an informal form; there is no exclusion list. A
    // failure names the file, the key and the word.
    [Theory]
    [InlineData("Strings.de.resx")]
    [InlineData("Fixed.de.resx")]
    public void GermanResources_HaveNoInformalAddress(string name)
    {
        Dictionary<string, string> german = LocalisationTests.Resx(name);
        Assert.NotEmpty(german);

        List<string> found = [];
        foreach (KeyValuePair<string, string> entry in german)
        {
            foreach (string word in InformalIn(entry.Value))
            {
                found.Add(name + ": " + entry.Key + ": " + word);
            }
        }

        Assert.True(found.Count == 0, "Informal German: " + string.Join("; ", found));
    }

    // AC-1, AC-5: the three texts of job 971 and their placeholders.
    [Fact]
    public void Job971Texts_ReadAsDecided()
    {
        string refused = LocalisationTests.Resx("Fixed.de.resx")["The relay refused the invite. Try again later."];
        Dictionary<string, string> strings = LocalisationTests.Resx("Strings.de.resx");
        string hint = strings["AddPeerHint"];
        string open = strings["IdentityEndingOpenToOthers"];

        Assert.Equal("Das Relay hat die Einladung abgelehnt. Bitte versuchen Sie es später erneut.", refused);
        Assert.Equal("Kontaktkarte oder Einladungscode einfügen.", hint);
        Assert.Equal("{0} ist auch für Gruppe oder andere lesbar.", open);
        Assert.Single(PlaceholderPattern().Matches(open));
        Assert.Equal("{0}", PlaceholderPattern().Match(open).Value);
        Assert.Empty(PlaceholderPattern().Matches(refused));
        Assert.Empty(PlaceholderPattern().Matches(hint));
    }

    private static List<string> InformalIn(string text)
    {
        string words = PlaceholderPattern().Replace(text, " ");
        return [.. WordPattern().Matches(words).Select(match => match.Value).Where(InformalWords.Contains)];
    }

    [GeneratedRegex(@"\{\d+(:[^}]*)?\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderPattern();

    [GeneratedRegex(@"\p{L}+", RegexOptions.CultureInvariant)]
    private static partial Regex WordPattern();
}
