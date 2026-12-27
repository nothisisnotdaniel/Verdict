using Verdict.Identity;

namespace Verdict.Desktop;

/// <summary>
/// The preset themes (docs/themes.md): Context's theme files, byte for byte, embedded as
/// <c>Verdict.Desktop.Themes.&lt;slug&gt;.json</c> and read with the same checked parser as a user's theme file
/// (<see cref="ThemeStore.Parse"/>). They are read-only: a user copies one with New theme…. Chosen as
/// <c>preset:&lt;slug&gt;</c>.
/// </summary>
internal static class ThemePresets
{
    /// <summary>The slug of Dim Cream, a dimmer Cream.</summary>
    public const string DimCream = "dim-cream";

    /// <summary>The prefix of a preset's embedded resource name.</summary>
    public const string ResourcePrefix = "Verdict.Desktop.Themes.";

    // The presets' slugs, in the order Settings shows them.
    private static readonly string[] Slugs = [DimCream];

    private static readonly Lazy<IReadOnlyList<CustomTheme>> Loaded = new(Load);

    /// <summary>The presets, in the order Settings shows them; one that cannot be read is left out.</summary>
    public static IReadOnlyList<CustomTheme> All => Loaded.Value;

    /// <summary>The preset <paramref name="slug"/>, or null when the app ships none by that slug.</summary>
    public static CustomTheme? Find(string? slug)
    {
        return All.FirstOrDefault(theme => string.Equals(theme.Slug, slug, StringComparison.Ordinal));
    }

    /// <summary>The embedded bytes of the preset <paramref name="slug"/>, or null when there is none.</summary>
    public static byte[]? Bytes(string slug)
    {
        using Stream? stream =
            typeof(ThemePresets).Assembly.GetManifestResourceStream(ResourcePrefix + slug + ".json");
        if (stream is null)
        {
            return null;
        }

        using MemoryStream copy = new();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static IReadOnlyList<CustomTheme> Load()
    {
        List<CustomTheme> presets = [];
        foreach (string slug in Slugs)
        {
            if (Bytes(slug) is { } bytes && ThemeStore.Parse(slug, bytes) is { } theme)
            {
                presets.Add(theme);
            }
        }

        return presets;
    }
}
