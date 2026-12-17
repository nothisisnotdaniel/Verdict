namespace Verdict.Core.Tests;

/// <summary>
/// A fact that runs only on Windows: it checks behaviour of the Windows file API (links, junctions, long paths). On
/// macOS and Linux the test is reported as skipped (the Windows leg of release.yml runs it).
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Checks the Windows file API, which exists only on Windows.";
        }
    }
}
