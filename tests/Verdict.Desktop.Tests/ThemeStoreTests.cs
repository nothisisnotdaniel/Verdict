using System.Runtime.Versioning;
using System.Text;
using Verdict.Core.Identity;
using Verdict.Core.Tests;
using Verdict.Core.Tests.Identity;
using Verdict.Identity;
using Verdict.Native;

namespace Verdict.Desktop.Tests;

/// <summary>Job 728: the theme files (AC-8, AC-9, AC-12) and settings.json version 3 (AC-1, AC-2). Each test has its
/// own temp folder; the modes are checked on macOS and Linux only.</summary>
public sealed class ThemeStoreTests : IDisposable
{
    /// <summary>Context's <c>Themes/dim-cream.json</c>, byte for byte.</summary>
    private const string DimCream = """
        {
          "name": "Dim Cream",
          "base": "cream",
          "colours": {},
          "cardColours": {
            "background": "#eee9df",
            "panel": "#e6e0d4",
            "frame": "#e6e0d4",
            "grey": "#5c5853",
            "line": "#d9d2c4",
            "accent": "#9f362d",
            "accent-strong": "#9f362d",
            "selected-row": "#e0d9cc",
            "tag-bg": "#dde3ea",
            "yellow": "#7a5600"
          }
        }

        """;

    /// <summary>A custom theme as Context writes it, with an unknown key and a bad colour added by hand.</summary>
    private const string ContextCustom = """
        {
          "name": "Ocean",
          "base": "dark",
          "colours": {
            "accent": "#3366FF",
            "todo-text": "#abcdef",
            "sparkle": "#000000",
            "red": "red"
          }
        }

        """;

    private const UnixFileMode OwnerFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode OwnerFolder = OwnerFile | UnixFileMode.UserExecute;

    private readonly TempFolder temp = new();

    public void Dispose()
    {
        temp.Dispose();
    }

    private string Themes => Path.Combine(temp.Path, ThemeStore.FolderName);

    // AC-9: the preset is Context's file byte for byte and reads with the same parser.
    [Fact]
    public void Preset_IsContextsFileAndParses()
    {
        byte[] bytes = ThemePresets.Bytes(ThemePresets.DimCream)!;

        Assert.Equal(Normal(DimCream), Encoding.UTF8.GetString(bytes));
        CustomTheme preset = Assert.Single(ThemePresets.All);
        Assert.Equal(("dim-cream", "Dim Cream", ThemeBase.Cream), (preset.Slug, preset.Name, preset.Base));
        Assert.Empty(preset.Colours);
        Assert.Equal(10, preset.CardColours.Count);
        Assert.Equal("#9f362d", preset.CardColours["accent-strong"]);
        Assert.Null(ThemePresets.Find("cream"));
    }

    // AC-9: Context's dim-cream.json copied into themes/ reads as a custom theme.
    [Fact]
    public void Read_ContextsDimCreamFile()
    {
        WriteTheme("dim", Normal(DimCream));

        CustomTheme theme = Store().Read("dim")!;

        Assert.Equal(("dim", "Dim Cream", ThemeBase.Cream), (theme.Slug, theme.Name, theme.Base));
        Assert.Equal(ThemePresets.Find(ThemePresets.DimCream)!.CardColours, theme.CardColours);
    }

    // AC-8, AC-9: a Context custom file reads; unknown keys and colours that are not #rrggbb are dropped, upper case
    // is read as lower case, todo-text is kept.
    [Fact]
    public void Read_ContextCustomFile_DropsUnknownKeysAndBadColours()
    {
        WriteTheme("ocean", Normal(ContextCustom));

        CustomTheme theme = Store().Read("ocean")!;

        Assert.Equal(("Ocean", ThemeBase.Dark), (theme.Name, theme.Base));
        Assert.Equal(
            new Dictionary<string, string> { ["accent"] = "#3366ff", ["todo-text"] = "#abcdef" },
            theme.Colours);
        Assert.Empty(theme.CardColours);
    }

    // AC-8, AC-9: an unknown base reads as System, card colours count only for Cream, Verdict colours may hold the
    // Verdict-only keys.
    [Theory]
    [InlineData("\"sepia\"", ThemeBase.System)]
    [InlineData("42", ThemeBase.System)]
    [InlineData("\"Dark\"", ThemeBase.System)]
    [InlineData("\"verdict\"", ThemeBase.Verdict)]
    [InlineData("\"light\"", ThemeBase.Light)]
    public void Read_BaseAndCardColours(string baseJson, ThemeBase expected)
    {
        WriteTheme("t", "{\"name\":\"T\",\"base\":" + baseJson + ",\"colours\":{\"open\":\"#123456\",\"pro\":\"#00ff00\"},"
            + "\"cardColours\":{\"background\":\"#ffffff\"}}");

        CustomTheme theme = Store().Read("t")!;

        Assert.Equal(expected, theme.Base);
        Assert.Equal(new Dictionary<string, string> { ["open"] = "#123456", ["pro"] = "#00ff00" }, theme.Colours);
        Assert.Empty(theme.CardColours);
    }

    // AC-8: every content refusal reads as null and never throws.
    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("\"name\"")]
    [InlineData("{\"name\":\"A\",\"name\":\"B\"}")]
    [InlineData("{\"name\":\"A\",\"colours\":{\"red\":\"#000000\",\"red\":\"#111111\"}}")]
    [InlineData("{\"base\":\"dark\"}")]
    [InlineData("{\"name\":42}")]
    [InlineData("{\"name\":\"\"}")]
    [InlineData("{\"name\":\" \\n\\t \"}")]
    [InlineData("{\"name\":\"A\"")]
    public void Read_RefusesBadContent(string json)
    {
        WriteTheme("bad", json);

        Assert.Null(Store().Read("bad"));
        Assert.Empty(Store().List());
    }

    // AC-8: a bad slug or a missing file reads as null; no path is built from a bad slug.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("../settings")]
    [InlineData("A")]
    [InlineData("-a")]
    [InlineData("a-")]
    [InlineData("a--b")]
    [InlineData("a.b")]
    [InlineData("missing")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void Read_RefusesBadSlugsAndMissingFiles(string? slug)
    {
        WriteTheme("ok", "{\"name\":\"Ok\"}");

        Assert.Null(Store().Read(slug));
        Assert.NotNull(Store().Read("ok"));
    }

    // AC-8: at most 16 KiB.
    [Fact]
    public void Read_RefusesAFileOver16KiB()
    {
        string json = "{\"name\":\"Big\"}";
        WriteTheme("exact", json + new string(' ', ThemeStore.MaxBytes - json.Length));
        WriteTheme("over", json + new string(' ', ThemeStore.MaxBytes - json.Length + 1));

        Assert.NotNull(Store().Read("exact"));
        Assert.Null(Store().Read("over"));
    }

    // AC-8: a link, a file open to group or others, a file of another owner.
    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void Read_RefusesLinksOpenFilesAndOtherOwners()
    {
        WriteTheme("real", "{\"name\":\"Real\"}");
        File.CreateSymbolicLink(Path.Combine(Themes, "link.json"), Path.Combine(Themes, "real.json"));
        WriteTheme("open", "{\"name\":\"Open\"}");
        File.SetUnixFileMode(Path.Combine(Themes, "open.json"), OwnerFile | UnixFileMode.GroupRead);

        Assert.NotNull(Store().Read("real"));
        Assert.Null(Store().Read("link"));
        Assert.Null(Store().Read("open"));
        Assert.Null(new ThemeStore(temp.Path, ThemeTokens.BaseColours, NativeFile.EffectiveUser()!.Value + 1,
            NativePlatform.Current).Read("real"));
        Assert.Equal(["real"], Store().List().Select(theme => theme.Slug));
    }

    // AC-9: sorted by name ignoring case, then ordinal, then slug; dot files, temp files, other names skipped.
    [Fact]
    public void List_SortsAndSkipsOtherFiles()
    {
        WriteTheme("b", "{\"name\":\"beta\"}");
        WriteTheme("a2", "{\"name\":\"Alpha\"}");
        WriteTheme("a1", "{\"name\":\"Alpha\"}");
        WriteTheme("a0", "{\"name\":\"alpha\"}");
        WriteTheme("c", "{\"name\":\"Gamma\"}");
        WriteFile(".hidden.json", "{\"name\":\"Hidden\"}");
        WriteFile(".c.json.new", "{\"name\":\"Temp\"}");
        WriteFile("Upper.json", "{\"name\":\"Upper\"}");
        WriteFile("notes.txt", "{\"name\":\"Notes\"}");
        Directory.CreateDirectory(Path.Combine(Themes, "folder.json"));

        IReadOnlyList<CustomTheme> themes = Store().List();

        Assert.Equal(["a1", "a2", "a0", "b", "c"], themes.Select(theme => theme.Slug));
    }

    // AC-9: at most 50 themes.
    [Fact]
    public void List_ShowsAtMost50()
    {
        for (int i = 0; i < 55; i++)
        {
            WriteTheme("t" + i.ToString("00", System.Globalization.CultureInfo.InvariantCulture),
                "{\"name\":\"T" + i.ToString("00", System.Globalization.CultureInfo.InvariantCulture) + "\"}");
        }

        IReadOnlyList<CustomTheme> themes = Store().List();

        Assert.Equal(ThemeStore.MaxThemes, themes.Count);
        Assert.Equal("t00", themes[0].Slug);
        Assert.Equal("t49", themes[^1].Slug);
    }

    // AC-9: no more than 1000 folder entries are looked at: the 1001st is never asked for.
    [Fact]
    public void Candidates_LookAtNoMoreThan1000Entries()
    {
        static IEnumerable<string> Entries()
        {
            for (int i = 0; i < ThemeStore.MaxScanned; i++)
            {
                yield return Path.Combine("themes", i == 0 ? "first.json" : "x" + i.ToString(
                    System.Globalization.CultureInfo.InvariantCulture) + ".txt");
            }

            throw new InvalidOperationException("Looked at entry 1001.");
        }

        Assert.Equal(["first"], ThemeStore.Candidates(Entries()));
    }

    // AC-12: only the keys that differ from the base are written, owner-only, through a temp file that is gone.
    [Fact]
    public void Create_WritesOnlyDifferingKeys()
    {
        Dictionary<string, string> colours = new(ThemeTokens.BaseColours(ThemeBase.Dark, card: false))
        {
            ["accent"] = "#112233",
            ["open"] = "#445566",
        };

        CustomTheme theme = Store().Create("  My Dark  ", ThemeBase.Dark, colours, colours);

        Assert.Equal(("my-dark", "My Dark"), (theme.Slug, theme.Name));
        string written = File.ReadAllText(Path.Combine(Themes, "my-dark.json"));
        Assert.Equal(
            "{\n  \"name\": \"My Dark\",\n  \"base\": \"dark\",\n  \"colours\": {\n    \"accent\": \"#112233\",\n"
                + "    \"open\": \"#445566\"\n  }\n}\n",
            written);
        Assert.Equal(["my-dark.json"], Directory.GetFiles(Themes).Select(Path.GetFileName));
        CustomTheme read = Store().Read("my-dark")!;
        Assert.Equal(theme.Colours, read.Colours);
    }

    // AC-12: a Cream theme writes cardColours too; the file round-trips.
    [Fact]
    public void Create_CreamWritesCardColours()
    {
        Dictionary<string, string> cards = new(ThemeTokens.BaseColours(ThemeBase.Cream, card: true))
        {
            ["background"] = "#eee9df",
        };

        Store().Create("Mine", ThemeBase.Cream, ThemeTokens.BaseColours(ThemeBase.Cream, card: false), cards);

        CustomTheme read = Store().Read("mine")!;
        Assert.Equal(ThemeBase.Cream, read.Base);
        Assert.Empty(read.Colours);
        Assert.Equal(new Dictionary<string, string> { ["background"] = "#eee9df" }, read.CardColours);
        Assert.Contains("\"cardColours\": {", File.ReadAllText(Path.Combine(Themes, "mine.json")),
            StringComparison.Ordinal);
    }

    // AC-12: the folder is 0700 and the file 0600.
    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void Create_IsOwnerOnly()
    {
        Store().Create("Mine", ThemeBase.Light, null, null);

        Assert.Equal(OwnerFolder, File.GetUnixFileMode(Themes));
        Assert.Equal(OwnerFile, File.GetUnixFileMode(Path.Combine(Themes, "mine.json")));
    }

    // AC-12: a taken slug gets -2, -3, and so on, within 40 characters; a name with no letters is "theme".
    [Fact]
    public void Create_TakenSlugsGetASuffixWithin40Characters()
    {
        ThemeStore store = Store();
        string longName = new('a', 60);

        Assert.Equal("ocean", store.Create("Ocean", ThemeBase.System, null, null).Slug);
        Assert.Equal("ocean-2", store.Create("ocean!", ThemeBase.System, null, null).Slug);
        Assert.Equal("ocean-3", store.Create("OCEAN", ThemeBase.System, null, null).Slug);
        Assert.Equal(new string('a', 40), store.Create(longName, ThemeBase.System, null, null).Slug);
        Assert.Equal(new string('a', 38) + "-2", store.Create(longName, ThemeBase.System, null, null).Slug);
        Assert.Equal("theme", store.Create("★★", ThemeBase.System, null, null).Slug);
        Assert.Equal(6, store.List().Count);
        Assert.All(Directory.GetFiles(Themes), file => Assert.True(new FileInfo(file).Length <= ThemeStore.MaxBytes));
    }

    // AC-10, AC-12: a name that is not 1 to 60 characters is refused and nothing is written.
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void Create_RefusesBadNames(string name)
    {
        Assert.Throws<ArgumentException>(() => Store().Create(name, ThemeBase.Light, null, null));

        Assert.False(Directory.Exists(Themes));
    }

    // AC-13: Rename keeps the slug, base and colours; Delete removes only that file.
    [Fact]
    public void RenameAndDelete()
    {
        ThemeStore store = Store();
        store.Create("Ocean", ThemeBase.Dark, new Dictionary<string, string> { ["red"] = "#aa0000" }, null);
        store.Create("Forest", ThemeBase.Light, null, null);
        WriteFile("notes.txt", "kept");

        CustomTheme renamed = store.Rename("ocean", "Deep Sea");
        store.Delete("forest");

        Assert.Equal(("ocean", "Deep Sea", ThemeBase.Dark), (renamed.Slug, renamed.Name, renamed.Base));
        Assert.Equal(["ocean"], store.List().Select(theme => theme.Slug));
        Assert.Equal("#aa0000", store.Read("ocean")!.Colours["red"]);
        Assert.Equal("kept", File.ReadAllText(Path.Combine(Themes, "notes.txt")));
        Assert.Throws<FileNotFoundException>(() => store.Delete("forest"));
        Assert.Throws<FileNotFoundException>(() => store.Rename("forest", "Again"));
        Assert.Throws<ArgumentException>(() => store.Delete("../notes"));
        Directory.CreateDirectory(Path.Combine(Themes, "folder.json"));
        Assert.Throws<FileNotFoundException>(() => store.Delete("folder"));
        Assert.True(Directory.Exists(Path.Combine(Themes, "folder.json")));
    }

    // AC-1, AC-2: version 2 loads as verdict; the first save writes version 3 with the theme and keeps the old file
    // as settings.v2.json (owner-only, never overwritten).
    [Fact]
    public void Settings_Version2MigratesToVersion3()
    {
        string version2 = "{\"version\":2,\"name\":\"Alice\",\"relayUrl\":null,"
            + "\"updates\":{\"enabled\":false,\"channel\":\"develop\",\"intervalHours\":6}}";
        string path = Path.Combine(temp.Path, SettingsStore.FileName);
        string copy = Path.Combine(temp.Path, SettingsStore.Version2FileName);
        WriteOwnerOnly(path, version2);
        SettingsStore store = new(temp.Path);

        VerdictSettings loaded = store.Load();
        Assert.Equal(VerdictSettings.DefaultTheme, loaded.Theme);
        store.Save(new VerdictSettings(loaded.Name, loaded.RelayUrl, loaded.Updates, "custom:ocean"));

        Assert.Equal(version2, File.ReadAllText(copy));
        string written = File.ReadAllText(path);
        Assert.Contains("\"version\": 4", written, StringComparison.Ordinal);
        Assert.Contains("\"appearance\": {\n    \"theme\": \"custom:ocean\"\n  }", Normal(written),
            StringComparison.Ordinal);
        VerdictSettings again = store.Load();
        Assert.Equal(("Alice", "custom:ocean", false, 6),
            (again.Name, again.Theme, again.Updates.Enabled, again.Updates.IntervalHours));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(OwnerFile, File.GetUnixFileMode(copy));
        }

        WriteOwnerOnly(path, version2.Replace("Alice", "Carol", StringComparison.Ordinal));
        store.Save(new VerdictSettings("Dan", null));
        Assert.Equal(version2, File.ReadAllText(copy));
        Assert.Equal(VerdictSettings.DefaultTheme, store.Load().Theme);
    }

    // AC-14: an unknown appearance.theme is kept as written (the app reads it as System); a version 3 file without
    // appearance is refused like any malformed file.
    [Fact]
    public void Settings_Version3KeepsAnUnknownThemeAndRefusesAMissingAppearance()
    {
        string path = Path.Combine(temp.Path, SettingsStore.FileName);
        string head = "{\"version\":3,\"name\":\"Alice\",\"relayUrl\":null,"
            + "\"updates\":{\"enabled\":true,\"channel\":null,\"intervalHours\":24}";
        WriteOwnerOnly(path, head + ",\"appearance\":{\"theme\":\"sepia\"}}");

        Assert.Equal("sepia", new SettingsStore(temp.Path).Load().Theme);

        WriteOwnerOnly(path, head + "}");
        Assert.Throws<IdentityException>(() => new SettingsStore(temp.Path).Load());
        WriteOwnerOnly(path, head + ",\"appearance\":{\"theme\":\"dark\",\"extra\":1}}");
        Assert.Throws<IdentityException>(() => new SettingsStore(temp.Path).Load());
    }

    private static string Normal(string text)
    {
        return text.Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static void WriteOwnerOnly(string path, string text)
    {
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes(text));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, OwnerFile);
        }
    }

    private ThemeStore Store()
    {
        return new ThemeStore(temp.Path, ThemeTokens.BaseColours);
    }

    private void WriteTheme(string slug, string json)
    {
        WriteFile(slug + ".json", json);
    }

    private void WriteFile(string name, string text)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(Themes);
        }
        else
        {
            Directory.CreateDirectory(Themes, OwnerFolder);
        }

        WriteOwnerOnly(Path.Combine(Themes, name), text);
    }
}
