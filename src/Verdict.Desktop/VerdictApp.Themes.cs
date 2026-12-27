using Verdict.Identity;

namespace Verdict.Desktop;

/// <summary>The stored theme choices (<c>appearance.theme</c>, docs/themes.md): a base name, <c>preset:&lt;slug&gt;</c>
/// or <c>custom:&lt;slug&gt;</c>.</summary>
internal static class ThemeChoice
{
    public const string PresetPrefix = "preset:";
    public const string CustomPrefix = "custom:";

    public static string Of(ThemeBase theme)
    {
        return ThemeBases.Name(theme);
    }

    public static string Preset(string slug)
    {
        return PresetPrefix + slug;
    }

    public static string Custom(string slug)
    {
        return CustomPrefix + slug;
    }

    /// <summary>The base a choice names exactly (<c>verdict</c>, <c>system</c>, …), or null.</summary>
    public static ThemeBase? BaseOf(string choice)
    {
        foreach (ThemeBase theme in ThemeBases.All)
        {
            if (string.Equals(choice, ThemeBases.Name(theme), StringComparison.Ordinal))
            {
                return theme;
            }
        }

        return null;
    }

    /// <summary>The name Settings shows for a base in the language of <paramref name="texts"/> ("Verdict" is never
    /// translated).</summary>
    public static string NameOf(ThemeBase theme, Texts texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        return theme switch
        {
            ThemeBase.Verdict => "Verdict",
            ThemeBase.Light => texts.Get("ThemeLight"),
            ThemeBase.Dark => texts.Get("ThemeDark"),
            ThemeBase.Cream => texts.Get("ThemeCream"),
            _ => texts.Get("ThemeSystem"),
        };
    }

    /// <summary>The name Settings shows for a base.</summary>
    public static string NameOf(ThemeBase theme)
    {
        return theme switch
        {
            ThemeBase.Verdict => "Verdict",
            ThemeBase.Light => "Light",
            ThemeBase.Dark => "Dark",
            ThemeBase.Cream => "Cream",
            _ => "System",
        };
    }
}

/// <summary>One theme button of Settings: its stored choice, its raw name (the page cleans it), and for a custom
/// theme its slug.</summary>
internal sealed class ThemeOption
{
    public ThemeOption(string choice, string name, string? slug)
    {
        Choice = choice;
        Name = name;
        Slug = slug;
    }

    public string Choice { get; }

    public string Name { get; }

    /// <summary>The slug of a custom theme; null for a built-in theme and a preset.</summary>
    public string? Slug { get; }
}

/// <summary>What the theme editor starts from: the base, every key at its merged value (for Cream: the sidebar set
/// in <see cref="Colours"/>, the card set in <see cref="CardColours"/>; else <see cref="CardColours"/> is empty) and
/// the raw name.</summary>
internal sealed class ThemeDraft
{
    public ThemeDraft(
        string name,
        ThemeBase baseTheme,
        IReadOnlyDictionary<string, string> colours,
        IReadOnlyDictionary<string, string> cardColours)
    {
        Name = name;
        Base = baseTheme;
        Colours = colours;
        CardColours = cardColours;
    }

    public string Name { get; }

    public ThemeBase Base { get; }

    public IReadOnlyDictionary<string, string> Colours { get; }

    public IReadOnlyDictionary<string, string> CardColours { get; }
}

/// <summary>The theme actions (docs/themes.md).</summary>
internal sealed partial class VerdictApp
{
    /// <summary>The text when a chosen or edited theme's file has gone.</summary>
    public const string ThemeGone = "That theme no longer exists.";

    /// <summary>The text when a theme name is not 1 to 60 characters.</summary>
    public const string ThemeNameInvalid = "A theme name must be 1 to 60 characters.";

    private readonly ThemeStore themeStore;

    /// <summary>Raised after the theme to apply changes (a choice, a saved, renamed or deleted theme, or
    /// <see cref="ReapplyTheme"/>), on any thread.</summary>
    public event Action? ThemeChanged;

    /// <summary>The theme buttons in order: Verdict, System, Light, Dark, Cream, the presets, the custom themes.
    /// </summary>
    public IReadOnlyList<ThemeOption> ThemeOptions
    {
        get
        {
            List<ThemeOption> options = [];
            foreach (ThemeBase theme in ThemeBases.All)
            {
                options.Add(new ThemeOption(ThemeChoice.Of(theme), ThemeChoice.NameOf(theme), null));
            }

            foreach (CustomTheme preset in ThemePresets.All)
            {
                options.Add(new ThemeOption(ThemeChoice.Preset(preset.Slug), preset.Name, null));
            }

            foreach (CustomTheme custom in themeStore.List())
            {
                options.Add(new ThemeOption(ThemeChoice.Custom(custom.Slug), custom.Name, custom.Slug));
            }

            return options;
        }
    }

    /// <summary>The stored theme choice, as written in settings.json.</summary>
    public string StoredTheme
    {
        get
        {
            lock (gate)
            {
                return settings.Theme;
            }
        }
    }

    /// <summary>The choice that applies: the stored one, or <c>system</c> when it names a theme that is gone or
    /// refused, a preset the app does not ship, or is not known.</summary>
    public string ShownTheme => Resolve(StoredTheme).Choice;

    /// <summary>What <c>verdictTheme</c> gets for the theme that applies: null for Verdict (app.css), else the
    /// token maps.</summary>
    public ThemeTokenMaps? ThemeMaps
    {
        get
        {
            (string choice, CustomTheme theme) = Resolve(StoredTheme);
            return choice == ThemeChoice.Of(ThemeBase.Verdict)
                ? null
                : ThemeTokens.Resolve(theme.Base, theme.Colours, theme.CardColours);
        }
    }

    /// <summary>The raw name of a choice that exists, or null.</summary>
    public string? ThemeName(string choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        return FindTheme(choice)?.Name;
    }

    /// <summary>Saves the theme choice in settings.json: null, <see cref="ThemeGone"/> when the choice names
    /// nothing that exists (nothing saved), or <see cref="SaveFailed"/> (the old choice stays).</summary>
    public string? SetTheme(string choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        if (FindTheme(choice) is null)
        {
            return ThemeGone;
        }

        string? error = SaveTheme(choice);
        if (error is null)
        {
            ThemeChanged?.Invoke();
            RaiseChanged();
        }

        return error;
    }

    /// <summary>The editor's start for a choice that exists (null otherwise): its base and every key at its merged
    /// value, from the OS light set of a two-mode base.</summary>
    public ThemeDraft? DraftOf(string choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        if (FindTheme(choice) is not { } theme)
        {
            return null;
        }

        bool cream = theme.Base == ThemeBase.Cream;
        IReadOnlyDictionary<string, string> colours =
            ThemeColours.Merged(theme.Colours, ThemeTokens.BaseColours(theme.Base, card: false));
        IReadOnlyDictionary<string, string> cardColours = cream
            ? ThemeColours.Merged(theme.CardColours, ThemeTokens.BaseColours(theme.Base, card: true))
            : new Dictionary<string, string>(StringComparer.Ordinal);
        return new ThemeDraft(theme.Name, theme.Base, colours, cardColours);
    }

    /// <summary>Writes a new theme and chooses it: null with the new choice in <paramref name="created"/>,
    /// <see cref="ThemeNameInvalid"/> (nothing written) or <see cref="SaveFailed"/>.</summary>
    public string? CreateTheme(
        string name,
        ThemeBase baseTheme,
        IReadOnlyDictionary<string, string> colours,
        IReadOnlyDictionary<string, string> cardColours,
        out string? created)
    {
        ArgumentNullException.ThrowIfNull(name);
        created = null;
        if (ThemeStore.CheckedName(name) is null)
        {
            return ThemeNameInvalid;
        }

        CustomTheme theme;
        try
        {
            theme = themeStore.Create(name, baseTheme, colours, cardColours);
        }
        catch (Exception error) when (IsStoreError(error))
        {
            return SaveFailed;
        }

        created = ThemeChoice.Custom(theme.Slug);
        string? saveError = SaveTheme(created);
        ThemeChanged?.Invoke();
        RaiseChanged();
        return saveError;
    }

    /// <summary>Writes the theme <paramref name="slug"/> anew: null, <see cref="ThemeNameInvalid"/>,
    /// <see cref="ThemeGone"/> when its file has gone (nothing written) or <see cref="SaveFailed"/>.</summary>
    public string? SaveCustomTheme(
        string slug,
        string name,
        ThemeBase baseTheme,
        IReadOnlyDictionary<string, string> colours,
        IReadOnlyDictionary<string, string> cardColours)
    {
        ArgumentNullException.ThrowIfNull(slug);
        ArgumentNullException.ThrowIfNull(name);
        if (ThemeStore.CheckedName(name) is null)
        {
            return ThemeNameInvalid;
        }

        if (themeStore.Read(slug) is null)
        {
            return ThemeGone;
        }

        try
        {
            themeStore.Save(slug, name, baseTheme, colours, cardColours);
        }
        catch (Exception error) when (IsStoreError(error))
        {
            return SaveFailed;
        }

        ThemeChanged?.Invoke();
        RaiseChanged();
        return null;
    }

    /// <summary>Renames the theme <paramref name="slug"/> (the slug stays): null, <see cref="ThemeNameInvalid"/>,
    /// <see cref="ThemeGone"/> or <see cref="SaveFailed"/>.</summary>
    public string? RenameTheme(string slug, string name)
    {
        ArgumentNullException.ThrowIfNull(slug);
        ArgumentNullException.ThrowIfNull(name);
        if (ThemeStore.CheckedName(name) is null)
        {
            return ThemeNameInvalid;
        }

        try
        {
            themeStore.Rename(slug, name);
        }
        catch (Exception error) when (error is FileNotFoundException or ArgumentException)
        {
            return ThemeGone;
        }
        catch (Exception error) when (IsStoreError(error))
        {
            return SaveFailed;
        }

        RaiseChanged();
        return null;
    }

    /// <summary>Deletes the file of the theme <paramref name="slug"/> and nothing else: null, <see cref="ThemeGone"/>
    /// or <see cref="SaveFailed"/>. A chosen theme that is deleted resolves to System; settings.json keeps it.
    /// </summary>
    public string? DeleteTheme(string slug)
    {
        ArgumentNullException.ThrowIfNull(slug);
        try
        {
            themeStore.Delete(slug);
        }
        catch (Exception error) when (error is FileNotFoundException or ArgumentException)
        {
            return ThemeGone;
        }
        catch (Exception error) when (IsStoreError(error))
        {
            return SaveFailed;
        }

        ThemeChanged?.Invoke();
        RaiseChanged();
        return null;
    }

    /// <summary>Applies the saved theme again (after an editor preview).</summary>
    public void ReapplyTheme()
    {
        ThemeChanged?.Invoke();
    }

    // The theme a choice names, or null: a base (no colours), a shipped preset or a custom theme that can be read.
    private CustomTheme? FindTheme(string choice)
    {
        if (ThemeChoice.BaseOf(choice) is { } theme)
        {
            Dictionary<string, string> none = new(StringComparer.Ordinal);
            return new CustomTheme(ThemeBases.Name(theme), ThemeChoice.NameOf(theme), theme, none, none);
        }

        if (choice.StartsWith(ThemeChoice.PresetPrefix, StringComparison.Ordinal))
        {
            return ThemePresets.Find(choice[ThemeChoice.PresetPrefix.Length..]);
        }

        if (choice.StartsWith(ThemeChoice.CustomPrefix, StringComparison.Ordinal))
        {
            return themeStore.Read(choice[ThemeChoice.CustomPrefix.Length..]);
        }

        return null;
    }

    private (string Choice, CustomTheme Theme) Resolve(string stored)
    {
        if (FindTheme(stored) is { } theme)
        {
            return (stored, theme);
        }

        string system = ThemeChoice.Of(ThemeBase.System);
        return (system, FindTheme(system)!);
    }

    private string? SaveTheme(string choice)
    {
        lock (gate)
        {
            VerdictSettings next = new(settings.Name, settings.RelayUrl, settings.Updates, choice, settings.Language);
            try
            {
                settingsStore.Save(next);
            }
            catch (Exception error) when (IsStoreError(error))
            {
                return SaveFailed;
            }

            settings = next;
        }

        return null;
    }
}
