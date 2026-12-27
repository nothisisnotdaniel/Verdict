namespace Verdict.Relay.Tests;

/// <summary>A fact that runs only on macOS and Linux (file modes); reported as skipped on Windows.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class UnixFactAttribute : FactAttribute
{
    public UnixFactAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "Unix file modes only.";
        }
    }
}

/// <summary>A fact that needs a folder its own user cannot write to: macOS and Linux, not as root (root writes to a
/// read-only folder anyway). Reported as skipped otherwise.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class UnixNonRootFactAttribute : FactAttribute
{
    public UnixNonRootFactAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "Unix file modes only.";
        }
        else if (string.Equals(Environment.UserName, "root", StringComparison.Ordinal))
        {
            Skip = "Root can write to a read-only folder.";
        }
    }
}

/// <summary>A theory that runs only on macOS and Linux (shell scripts); reported as skipped on Windows.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class UnixTheoryAttribute : TheoryAttribute
{
    public UnixTheoryAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "Shell scripts only.";
        }
    }
}
