namespace Verdict.Desktop.Tests;

/// <summary>The limit the linked <see cref="StaleClick"/> uses, as in the desktop tests' own <c>Wait</c>.</summary>
internal static class Wait
{
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
}
