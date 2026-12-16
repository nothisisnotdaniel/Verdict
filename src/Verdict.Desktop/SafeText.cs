using System.Text;

namespace Verdict.Desktop;

/// <summary>
/// Makes peer text safe to render (a copy of Context's <c>SafeText</c> and <c>DesktopText.OneLine</c>): control
/// characters never reach the page; each one becomes a visible <see cref="Placeholder"/>, so the user can see
/// something was there. Razor encodes the result, so markup in peer text shows as literal text.
/// </summary>
internal static class SafeText
{
    /// <summary>Shown in place of each control character (U+FFFD REPLACEMENT CHARACTER).</summary>
    public const char Placeholder = '�';

    private const string Tab = "    ";

    /// <summary>
    /// Keeps <c>\n</c>, turns <c>\r\n</c> into <c>\n</c> and <c>\t</c> into 4 spaces, and replaces every other C0
    /// control (U+0000 to U+001F, including a lone <c>\r</c>), DEL (U+007F) and C1 control (U+0080 to U+009F) with
    /// one <see cref="Placeholder"/>. All other characters are kept.
    /// </summary>
    public static string Clean(string? text)
    {
        if (text is null)
        {
            return "";
        }

        if (!NeedsCleaning(text))
        {
            return text;
        }

        StringBuilder builder = new(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                continue;
            }

            if (c == '\n')
            {
                builder.Append('\n');
            }
            else if (c == '\t')
            {
                builder.Append(Tab);
            }
            else if (IsControl(c))
            {
                builder.Append(Placeholder);
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    /// <summary><see cref="Clean"/>, then every line break becomes a space: for names, titles and list rows.</summary>
    public static string OneLine(string? text)
    {
        return Clean(text).Replace('\n', ' ');
    }

    private static bool NeedsCleaning(string text)
    {
        foreach (char c in text)
        {
            if (c != '\n' && IsControl(c))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsControl(char c)
    {
        return c <= '\u001F' || (c >= '\u007F' && c <= '\u009F');
    }
}
