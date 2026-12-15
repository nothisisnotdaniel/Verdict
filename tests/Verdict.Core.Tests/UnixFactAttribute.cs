namespace Verdict.Core.Tests;

/// <summary>
/// A fact that runs only on macOS and Linux: it starts <c>sh</c>, <c>python3</c> or <c>git</c>, which a Windows runner
/// may not have on its path. On Windows the test is reported as skipped (the Windows leg of release.yml runs it).
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class UnixFactAttribute : FactAttribute
{
    public UnixFactAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "Needs sh, python3 and git, which run only on macOS and Linux here.";
        }
    }
}

/// <summary>A theory that runs only on macOS and Linux, as <see cref="UnixFactAttribute"/> does.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class UnixTheoryAttribute : TheoryAttribute
{
    public UnixTheoryAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "Needs sh, python3 and git, which run only on macOS and Linux here.";
        }
    }
}
