using Microsoft.JSInterop;

namespace Verdict.Desktop;

/// <summary>Calls <c>verdictTheme</c> in <c>verdict.js</c> (docs/themes.md): null removes the theme sheet, maps
/// replace it.</summary>
internal static class ThemeScript
{
    /// <summary>The function in <c>verdict.js</c>.</summary>
    public const string Function = "verdictTheme";

    /// <summary>Applies <paramref name="maps"/>; a webview that is gone or refuses the call keeps its look.</summary>
    public static async Task Apply(IJSRuntime js, ThemeTokenMaps? maps)
    {
        ArgumentNullException.ThrowIfNull(js);
        try
        {
            await js.InvokeVoidAsync(Function, maps);
        }
        catch (Exception error) when (error is JSException or JSDisconnectedException or TaskCanceledException
            or ObjectDisposedException or InvalidOperationException)
        {
            // The page keeps the sheet it has; the next change applies again.
        }
    }
}
