using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Verdict.Core;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 737: the resource files (AC-1, AC-2), the Razor sources without English text (AC-3), the language a
/// system culture gives with its date formats (AC-5) and the counts and plurals of both languages (AC-8). Source
/// tests read the files from the repository; nothing here waits.</summary>
public sealed partial class LocalisationTests
{
    private static readonly string[] FixedTypes =
    [
        "IdentityException", "DecisionException", "DecisionJsonException", "RelayException", "StoreException",
        "RequestFileFullException",
    ];

    // Job 758, AC-2: whole-sentence literals the widened rule finds that Fixed.resx leaves out, each with its reason.
    // No text a page passes to Texts.Fixed belongs here. Today the rule needs no exclusion.
    private static readonly (string Text, string Reason)[] NotFixed = [];

    // The words a Razor file may show as they are (AC-3): the app's name, the tag, and the language names.
    private static readonly HashSet<string> AllowedWords = new(StringComparer.Ordinal)
    {
        "Verdict", "E2EE", "English", "Deutsch",
    };

    private static readonly string[] Directives =
    [
        "using", "inherits", "implements", "inject", "page", "typeparam", "attribute", "layout", "namespace",
    ];

    private static readonly string[] Blocks = ["if", "foreach", "for", "while", "switch", "lock", "using"];

    private static readonly DateTimeOffset Evening = new(2026, 12, 16, 20, 32, 0, TimeSpan.Zero);

    // AC-1: every name of Strings.resx and Fixed.resx has a non-blank German entry with the same placeholders, and
    // the German files have no other names.
    [Theory]
    [InlineData("Strings")]
    [InlineData("Fixed")]
    public void GermanResources_MatchTheEnglishNames(string name)
    {
        Dictionary<string, string> english = Resx(name + ".resx");
        Dictionary<string, string> german = Resx(name + ".de.resx");

        Assert.NotEmpty(english);
        Assert.Equal(english.Keys.Order(StringComparer.Ordinal), german.Keys.Order(StringComparer.Ordinal));
        Assert.All(english, entry =>
        {
            string translated = german[entry.Key];
            Assert.False(string.IsNullOrWhiteSpace(translated), entry.Key + ": blank");
            Assert.Equal(Placeholders(entry.Value), Placeholders(translated));
        });
    }

    // Job 758, AC-3: no German fixed text is its English name left as it was.
    [Fact]
    public void GermanFixedTexts_DifferFromTheEnglish()
    {
        Dictionary<string, string> german = Resx("Fixed.de.resx");

        Assert.True(german.Count >= 129, $"only {german.Count} fixed texts");
        Assert.All(german, entry => Assert.NotEqual(entry.Key, entry.Value));
    }

    // AC-2: Fixed.resx names exactly the VerdictApp and RequestService constants that end in ".", the single
    // literals thrown as a whole message by the fixed exception types in Core (without Outputs/), Identity, Requests
    // and Desktop, and (job 758) every whole-sentence literal of the same sources that is a const value or stands
    // alone after return, =, ?, : or ?? (FixedSentences), less the entries of NotFixed.
    [Fact]
    public void FixedResource_NamesExactlyTheFixedTexts()
    {
        SortedSet<string> expected = new(StringComparer.Ordinal);
        const BindingFlags Constants = BindingFlags.Public | BindingFlags.Static;
        FieldInfo[] fields =
            [.. typeof(VerdictApp).GetFields(Constants), .. typeof(RequestService).GetFields(Constants)];
        foreach (FieldInfo field in fields)
        {
            if (field.IsLiteral && field.GetRawConstantValue() is string text && text.EndsWith('.'))
            {
                expected.Add(text);
            }
        }

        Regex thrown = new(
            @"new\s+(?:" + string.Join('|', FixedTypes) + @")\(\s*""((?:[^""\\]|\\.)*)""\s*[,)]",
            RegexOptions.CultureInvariant);
        foreach (string file in FixedSources())
        {
            string source = File.ReadAllText(file);
            foreach (Match match in thrown.Matches(source))
            {
                expected.Add(Regex.Unescape(match.Groups[1].Value));
            }

            expected.UnionWith(FixedSentences(source));
        }

        Assert.All(NotFixed, entry =>
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Reason), entry.Text + ": no reason");
            Assert.True(expected.Remove(entry.Text), entry.Text + ": not found by the rule");
        });
        Assert.Contains(VerdictApp.LanguageRefused, expected);
        Assert.Contains(RequestService.VerdictGiven, expected);
        Assert.Contains("The name is blank.", expected);
        Assert.Contains("The question is blank.", expected);
        Assert.Contains("The request is not known.", expected);
        Assert.Contains("The comment is too large to send.", expected);
        Assert.Contains("The data folder is in use by another program.", expected);
        Assert.Equal(expected, new SortedSet<string>(Resx("Fixed.resx").Keys, StringComparer.Ordinal));
        Assert.All(Resx("Fixed.resx"), entry => Assert.Equal(entry.Key, entry.Value));
    }

    // Job 758, AC-2: the scanner finds a whole sentence that is a const value or stands alone after return, =, ?, :
    // or ??, and skips concatenations, comments, comparisons, texts that are no whole sentence and the arguments of
    // an exception type outside FixedTypes.
    [Fact]
    public void FixedSentences_FindsWhatTheRuleNames()
    {
        string source = string.Join('\n',
            "internal sealed class Sample",
            "{",
            "    public const string Error = \"The sample is not valid.\";",
            "    // return \"A line comment.\";",
            "    /* string x = \"A block comment.\"; */",
            "    /// <summary>Returns \"A doc comment.\"</summary>",
            "    private string? last = \"An assigned text.\";",
            "    public string? Check(bool flag, string? name, char mark)",
            "    {",
            "        if (mark == '\"' || name == \"A compared text.\")",
            "        {",
            "            return \"A returned text.\";",
            "        }",
            "",
            "        last = flag ? \"The first branch.\" : \"The second branch.\";",
            "        last = name ?? \"The fallback text.\";",
            "        last = \"A joined text.\" + name;",
            "        last = name + \"Another joined text.\";",
            "        last = \"A \\\"quoted\\\" text.\";",
            "        last = @\"C:\\\" + \"A text after a verbatim one.\";",
            "        last = \"lower case text.\";",
            "        last = \"Oneword.\";",
            "        last = \"No full stop\";",
            "        last = \"The {0} placeholder.\";",
            "        Log(\"An argument text.\");",
            "        if (flag)",
            "        {",
            "            throw new InvalidOperationException(",
            "                flag ? \"Another type (one).\" : \"Another type (two).\");",
            "        }",
            "",
            "        throw new DecisionException(flag ? \"A fixed type (one).\" : \"A fixed type (two).\");",
            "    }",
            "}");

        Assert.Equal(
            [
                "The sample is not valid.", "An assigned text.", "A returned text.", "The first branch.",
                "The second branch.", "The fallback text.", "A \"quoted\" text.", "A fixed type (one).",
                "A fixed type (two).",
            ],
            FixedSentences(source));
    }

    // AC-3: no Razor file has English text in element content or in title, aria-label, placeholder or Text outside
    // @ expressions, beyond the allowed words and symbols.
    [Fact]
    public void Razor_HasNoEnglishText()
    {
        string[] files =
        [
            .. Directory.GetFiles(Path.Combine(RepoRoot(), "src", "Verdict.Desktop"), "*.razor"),
            .. Directory.GetFiles(Path.Combine(RepoRoot(), "src", "Verdict.DecisionUi"), "*.razor"),
        ];

        Assert.True(files.Length >= 15, $"only {files.Length} Razor files");
        Assert.Contains(files, file => Path.GetFileName(file) == "DecisionScreen.razor");
        List<string> found = [];
        foreach (string file in files)
        {
            foreach (string text in ShownText(File.ReadAllText(file)))
            {
                found.Add(Path.GetFileName(file) + ": " + text);
            }
        }

        Assert.Empty(found);
    }

    // AC-3: the scanner itself finds English in content and in the checked attributes, and ignores @ expressions.
    [Fact]
    public void Razor_ScannerFindsEnglish()
    {
        Assert.Equal(["Save"], ShownText("<button class=\"save\">Save</button>"));
        Assert.Equal(["title=\"Pages\""], ShownText("<nav title=\"Pages\"></nav>"));
        Assert.Equal(["Round"], ShownText("<p>Round @view.Round</p>"));
        Assert.Empty(ShownText("<p>@Texts.Get(\"Save\") · @(a ? \"x\" : \"y\")</p>"));
        Assert.Empty(ShownText("<span title=\"@Texts.Get(\"Pages\")\">E2EE</span>\n@code {\n    string x = \"Hi\";\n}"));
        Assert.Empty(ShownText("@if (count > 0)\n{\n    string name = Texts.Format(\n        \"A\", b);\n    <p>+</p>\n}"));
    }

    // AC-5: a system culture whose language is de gives German, any other English; System uses its dates.
    [Theory]
    [InlineData("de-CH", true)]
    [InlineData("de-DE", true)]
    [InlineData("fr-FR", false)]
    [InlineData("en-US", false)]
    public void System_FollowsTheSystemCulture(string culture, bool german)
    {
        Texts texts = VerdictApp.TextsOf(VerdictSettings.LanguageSystem, CultureInfo.GetCultureInfo(culture));

        Assert.Equal(german, texts.German);
        Assert.Equal(german ? "Einstellungen" : "Settings", texts.Get("NavSettings"));
        Assert.Equal(german ? "Der Name ist leer." : "The name is blank.", texts.Fixed(RequestService.NameBlank));
        Assert.Equal(culture, texts.Culture.Name);
    }

    // AC-5: a deadline shows in the culture's short date and time: de-DE "16.12.2026 20:32"; English (en) in the
    // English format; the zone is the clock's.
    [Fact]
    public void Date_FollowsTheCulture()
    {
        FakeTimeProvider clock = new(Evening);
        clock.SetLocalTimeZone(TimeZoneInfo.Utc);

        Assert.Equal("16.12.2026 20:32", new Texts(TestCulture.German).Date(Evening, clock));
        Assert.Equal(
            "12/16/2026 8:32 PM",
            TestCulture.Plain(VerdictApp.TextsOf(VerdictSettings.LanguageEnglish, TestCulture.German).Date(Evening, clock)));
        Assert.Equal(
            "16.12.2026 20:32",
            VerdictApp.TextsOf(VerdictSettings.LanguageGerman, TestCulture.English).Date(Evening, clock));
        Assert.Equal(
            "16.12.2026 20:32",
            VerdictApp.TextsOf(VerdictSettings.LanguageSystem, CultureInfo.GetCultureInfo("de-CH")).Date(Evening, clock));
    }

    // AC-8: counts and plurals follow the language.
    [Fact]
    public void Counts_FollowTheLanguage()
    {
        Texts german = new(TestCulture.German);
        DateTimeOffset now = Evening;

        Assert.Equal("1 Kommentar", Shown.Comments(1, german));
        Assert.Equal("2 Kommentare", Shown.Comments(2, german));
        Assert.Equal("1 comment", Shown.Comments(1, Texts.English));
        Assert.Equal("2 comments", Shown.Comments(2, Texts.English));
        Assert.Equal("2 von 3 Entscheidern haben geantwortet", Shown.Answered(2, 3, german));
        Assert.Equal("1 von 3 Entscheidern hat geantwortet", Shown.Answered(1, 3, german));
        Assert.Equal("2 of 3 deciders answered", Shown.Answered(2, 3, Texts.English));
        Assert.Equal("Letzter Kontakt vor 5 Min.", RelayStatus.Contact(now.AddMinutes(-5), now, german));
        Assert.Equal("Last contact 5 min ago", RelayStatus.Contact(now.AddMinutes(-5), now));
        Assert.Equal("Kein Kontakt seit dem Start", RelayStatus.Contact(null, now, german));
        Assert.Equal("1.234", german.Number(1234));
        Assert.Equal("1,234", Texts.English.Number(1234));
    }

    // AC-8: the German rule names and statuses, and the English ones unchanged.
    [Fact]
    public void Labels_FollowTheLanguage()
    {
        Texts german = new(TestCulture.German);

        Assert.Equal("Mehrheit", Shown.Rule(DecisionRule.Majority, german));
        Assert.Equal("Majority", Shown.Rule(DecisionRule.Majority, Texts.English));
        Assert.Equal("Entwurf", Shown.Status(RequestStatus.Draft, german));
        Assert.Equal("Releases", UpdateChannels.Label(UpdateChannel.Release));
        Assert.Equal("Develop-Vorabversionen", UpdateChannels.Label(UpdateChannel.Develop, german));
    }

    // AC-7: Fixed() keeps any text it does not know, and English texts stay English.
    [Fact]
    public void Fixed_KeepsUnknownText()
    {
        Texts german = new(TestCulture.German);

        Assert.Equal("Not a fixed text.", german.Fixed("Not a fixed text."));
        Assert.Null(german.Fixed(null));
        Assert.Equal(RequestService.NameBlank, Texts.English.Fixed(RequestService.NameBlank));
        Assert.Equal(
            RequestService.NameBlank, new Texts(CultureInfo.GetCultureInfo("fr-FR")).Fixed(RequestService.NameBlank));
    }

    /// <summary>Job 758: the whole-sentence string literals of a C# source (upper-case first letter, a space, a final
    /// ".", no "{") that are the value of a const or stand alone after <c>return</c>, <c>=</c>, <c>?</c>, <c>:</c>
    /// or <c>??</c>, in source order. Comments, parts of a <c>+</c> concatenation, comparisons and the arguments of
    /// an exception type outside <see cref="FixedTypes"/> do not count.</summary>
    internal static List<string> FixedSentences(string source)
    {
        string code = OtherExceptionPattern().Replace(WithoutComments(source), match =>
            FixedTypes.Contains(match.Groups[1].Value) ? match.Value : " ");
        List<string> found = [];
        foreach (Match match in SentencePattern().Matches(code))
        {
            string text = Regex.Unescape(match.Groups[1].Value);
            if (match.Groups[2].Value != "+" && text.Length > 0 && char.IsUpper(text[0]) && text.Contains(' ')
                && text.EndsWith('.') && !text.Contains('{'))
            {
                found.Add(text);
            }
        }

        return found;
    }

    // The source without its // and /* */ comments; string and char literals stay as they are.
    private static string WithoutComments(string source)
    {
        StringBuilder kept = new();
        int at = 0;
        while (at < source.Length)
        {
            int end = at + 1;
            bool comment = false;
            if (source.AsSpan(at).StartsWith("//", StringComparison.Ordinal))
            {
                end = source.IndexOf('\n', at);
                comment = true;
            }
            else if (source.AsSpan(at).StartsWith("/*", StringComparison.Ordinal))
            {
                end = source.IndexOf("*/", at + 2, StringComparison.Ordinal);
                end = end < 0 ? end : end + 2;
                comment = true;
            }
            else if (source.AsSpan(at).StartsWith("\"\"\"", StringComparison.Ordinal))
            {
                end = source.IndexOf("\"\"\"", at + 3, StringComparison.Ordinal);
                end = end < 0 ? end : end + 3;
            }
            else if (source[at] == '"' && at > 0 && source[at - 1] == '@')
            {
                end = VerbatimEnd(source, at);
            }
            else if (source[at] is '"' or '\'')
            {
                end = LiteralEnd(source, at);
            }

            end = end < 0 || end > source.Length ? source.Length : end;
            kept.Append(comment ? " " : source[at..end]);
            at = end;
        }

        return kept.ToString();
    }

    // Past the closing quote of the string or char literal opening at start.
    private static int LiteralEnd(string source, int start)
    {
        int at = start + 1;
        while (at < source.Length && source[at] != source[start] && source[at] != '\n')
        {
            at += source[at] == '\\' ? 2 : 1;
        }

        return at + 1;
    }

    // Past the closing quote of the verbatim string opening at start ("" is a quote inside it).
    private static int VerbatimEnd(string source, int start)
    {
        int at = start + 1;
        while (at < source.Length)
        {
            if (source[at] == '"')
            {
                if (at + 1 < source.Length && source[at + 1] == '"')
                {
                    at++;
                }
                else
                {
                    break;
                }
            }

            at++;
        }

        return at + 1;
    }

    /// <summary>The English left in a Razor source after its comments, its <c>@code</c> block, its @ expressions and
    /// its C# lines are taken out: each text run in element content, and each checked attribute with letters.</summary>
    internal static List<string> ShownText(string razor)
    {
        string text = CommentPattern().Replace(razor, " ");
        int code = CodePattern().Match(text) is { Success: true } match ? match.Index : text.Length;
        text = RemoveExpressions(text[..code]);
        List<string> found = [];
        StringBuilder content = new();
        int at = 0;
        while (at < text.Length)
        {
            if (text[at] == '<' && at + 1 < text.Length && (char.IsLetter(text[at + 1]) || text[at + 1] == '/'))
            {
                int end = TagEnd(text, at);
                string tag = text[at..end];
                foreach (Match attribute in AttributePattern().Matches(tag))
                {
                    string value = attribute.Groups[2].Value;
                    if (value != "https://" && HasEnglish(value))
                    {
                        found.Add(attribute.Groups[1].Value + "=\"" + value + "\"");
                    }
                }

                content.Append('\n');
                at = end;
                continue;
            }

            content.Append(text[at]);
            at++;
        }

        foreach (string line in content.ToString().Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.Length > 0 && !IsCodeLine(trimmed) && HasEnglish(trimmed))
            {
                found.Add(trimmed);
            }
        }

        return found;
    }

    private static bool IsCodeLine(string line)
    {
        return line.EndsWith(';') || line.EndsWith('{') || line.EndsWith('(') || line.EndsWith(',')
            || line.StartsWith('{') || line.StartsWith('}') || line.StartsWith("else", StringComparison.Ordinal)
            || line.StartsWith("case ", StringComparison.Ordinal)
            || line.StartsWith("default:", StringComparison.Ordinal);
    }

    private static bool HasEnglish(string text)
    {
        return WordPattern().Matches(text).Any(word => !AllowedWords.Contains(word.Value));
    }

    // The end of the tag starting at start: past its '>', skipping quoted attribute values.
    private static int TagEnd(string text, int start)
    {
        char quote = '\0';
        for (int at = start + 1; at < text.Length; at++)
        {
            char c = text[at];
            if (quote != '\0')
            {
                quote = c == quote ? '\0' : quote;
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '>')
            {
                return at + 1;
            }
        }

        return text.Length;
    }

    // Replaces every @ expression, @{ } block, control-flow head and directive line with a space.
    private static string RemoveExpressions(string text)
    {
        StringBuilder kept = new();
        int at = 0;
        while (at < text.Length)
        {
            if (text[at] != '@' || at + 1 >= text.Length)
            {
                kept.Append(text[at]);
                at++;
                continue;
            }

            char next = text[at + 1];
            if (next is '(' or '{')
            {
                at = Balanced(text, at + 1);
            }
            else if (next == '*')
            {
                at += 2;
            }
            else if (char.IsLetter(next) || next == '_')
            {
                at = Implicit(text, at + 1);
            }
            else
            {
                kept.Append(text[at]);
                at++;
                continue;
            }

            kept.Append(' ');
        }

        return kept.ToString();
    }

    // The end of an implicit expression, a control-flow head or a directive line starting at start.
    private static int Implicit(string text, int start)
    {
        int at = Identifier(text, start);
        string word = text[start..at];
        if (Directives.Contains(word) && (start < 2 || text[start - 2] == '\n'))
        {
            int line = text.IndexOf('\n', at);
            return line < 0 ? text.Length : line;
        }

        if (Blocks.Contains(word))
        {
            while (at < text.Length && char.IsWhiteSpace(text[at]))
            {
                at++;
            }

            return at < text.Length && text[at] == '(' ? Balanced(text, at) : at;
        }

        while (at < text.Length)
        {
            if (text[at] is '(' or '[')
            {
                at = Balanced(text, at);
            }
            else if (text[at] == '.' && at + 1 < text.Length && (char.IsLetter(text[at + 1]) || text[at + 1] == '_'))
            {
                at = Identifier(text, at + 1);
            }
            else
            {
                break;
            }
        }

        return at;
    }

    private static int Identifier(string text, int start)
    {
        int at = start;
        while (at < text.Length && (char.IsLetterOrDigit(text[at]) || text[at] == '_'))
        {
            at++;
        }

        return at;
    }

    // The end of the bracketed run opening at start, skipping C# strings and chars.
    private static int Balanced(string text, int start)
    {
        int depth = 0;
        int at = start;
        while (at < text.Length)
        {
            char c = text[at];
            if (c is '"' or '\'')
            {
                at++;
                while (at < text.Length && text[at] != c)
                {
                    at += text[at] == '\\' ? 2 : 1;
                }
            }
            else if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}')
            {
                depth--;
                if (depth == 0)
                {
                    return at + 1;
                }
            }

            at++;
        }

        return text.Length;
    }

    internal static Dictionary<string, string> Resx(string name)
    {
        XDocument document = XDocument.Load(Path.Combine(RepoRoot(), "src", "Verdict.Desktop", "Resources", name));
        return document.Root!.Elements("data").ToDictionary(
            data => (string)data.Attribute("name")!,
            data => (string)data.Element("value")!,
            StringComparer.Ordinal);
    }

    private static string[] Placeholders(string text)
    {
        return [.. PlaceholderPattern().Matches(text).Select(match => match.Value).Distinct().Order(StringComparer.Ordinal)];
    }

    private static IEnumerable<string> FixedSources()
    {
        string src = Path.Combine(RepoRoot(), "src");
        string outputs = Path.Combine(src, "Verdict.Core", "Outputs") + Path.DirectorySeparatorChar;
        foreach (string project in new[] { "Verdict.Core", "Verdict.Identity", "Verdict.Requests", "Verdict.Desktop" })
        {
            foreach (string file in Directory.GetFiles(Path.Combine(src, project), "*.cs", SearchOption.AllDirectories))
            {
                string separated = Path.DirectorySeparatorChar.ToString();
                bool built = file.Contains(separated + "bin" + separated, StringComparison.Ordinal)
                    || file.Contains(separated + "obj" + separated, StringComparison.Ordinal);
                if (!built && !file.StartsWith(outputs, StringComparison.Ordinal))
                {
                    yield return file;
                }
            }
        }
    }

    internal static string RepoRoot()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Verdict.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }

    [GeneratedRegex(@"@\*.*?\*@", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex CommentPattern();

    [GeneratedRegex(@"^@code\s*\{", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();

    [GeneratedRegex(@"\b(title|aria-label|placeholder|Text)=""([^""]*)""", RegexOptions.CultureInvariant)]
    private static partial Regex AttributePattern();

    [GeneratedRegex(@"\p{L}[\p{L}\p{N}]*", RegexOptions.CultureInvariant)]
    private static partial Regex WordPattern();

    [GeneratedRegex(@"\{\d+\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderPattern();

    // A literal after return, =, ?, : or ?? (not ==, != or a lambda's =>); group 2 is the first character after it.
    [GeneratedRegex(
        @"(?:\breturn|\?\?|(?<![=!<>])=(?![=>])|[?:])\s*""((?:[^""\\\n]|\\.)*)""(?=\s*(\S))",
        RegexOptions.CultureInvariant)]
    private static partial Regex SentencePattern();

    // new SomeException( ... ) with its balanced argument list.
    [GeneratedRegex(
        @"\bnew\s+(\w+Exception)\s*\((?>[^()""]+|""(?:[^""\\\n]|\\.)*""|\((?<depth>)|\)(?<-depth>))*(?(depth)(?!))\)",
        RegexOptions.CultureInvariant)]
    private static partial Regex OtherExceptionPattern();
}
