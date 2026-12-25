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

/// <summary>A fact that needs a file in the temp folder to keep set-user-ID, set-group-ID or sticky after a chmod to
/// <see cref="Requested"/>: macOS and Linux only, and skipped where the file system or the OS drops every one of them
/// (or refuses the mode). Job 896.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class UnixSpecialBitsFactAttribute : FactAttribute
{
    /// <summary>The special bits.</summary>
    public const UnixFileMode Special = UnixFileMode.SetUser | UnixFileMode.SetGroup | UnixFileMode.StickyBit;

    /// <summary>0755.</summary>
    public const UnixFileMode Permissions = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    /// <summary>7755: every special bit on top of 0755.</summary>
    public const UnixFileMode Requested = Special | Permissions;

    public UnixSpecialBitsFactAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "Unix file modes only.";
        }
        else if (!TempFileKeepsASpecialBit())
        {
            Skip = "The temp folder's file system keeps no set-user-ID, set-group-ID or sticky bit on a file.";
        }
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static bool TempFileKeepsASpecialBit()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("verdict-special-bits-");
        try
        {
            string file = Path.Combine(folder.FullName, "probe");
            File.WriteAllText(file, "probe");
            try
            {
                File.SetUnixFileMode(file, Requested);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return false;
            }

            bool kept = (File.GetUnixFileMode(file) & Special) != 0;
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return kept;
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
