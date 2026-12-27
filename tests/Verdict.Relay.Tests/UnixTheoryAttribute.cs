namespace Verdict.Relay.Tests;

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
