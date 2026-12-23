using System.Runtime.InteropServices;

namespace Verdict.Native;

/// <summary>The Unix flavour whose open flags and <c>struct stat</c> layout <see cref="UnixFile"/> uses:
/// <see cref="Current"/> in the app; tests pass one it does not know.</summary>
internal readonly record struct NativePlatform(bool IsMacOS, bool IsLinux, Architecture Architecture)
{
    public static NativePlatform Current { get; } = new(
        OperatingSystem.IsMacOS(), OperatingSystem.IsLinux(), RuntimeInformation.ProcessArchitecture);
}
