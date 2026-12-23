using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Verdict.Native;

/// <summary>The kernel32 calls Verdict.Identity and Verdict.Outputs share (<c>CreateFileW</c>,
/// <c>GetFileInformationByHandle</c>, <c>GetFileType</c>), their shared constants and the long path form
/// (docs/native.md).</summary>
internal static partial class WindowsFile
{
    internal const uint GenericRead = 0x80000000;
    internal const uint GenericWrite = 0x40000000;
    internal const uint OpenExisting = 3;
    internal const uint OpenAlways = 4;
    internal const uint OpenReparsePoint = 0x00200000;
    internal const uint BackupSemantics = 0x02000000;
    internal const uint AttributeFolder = 0x10;
    internal const uint AttributeReparsePoint = 0x400;
    internal const uint FileTypeDisk = 1;

    private const string Library = "kernel32.dll";

    /// <summary>A full Windows path in the form that <c>CreateFileW</c> takes at any length: <c>\\?\C:\…</c>, and
    /// <c>\\?\UNC\server\share\…</c> for a share. A path that already starts with <c>\\?\</c> or
    /// <c>\\.\</c> stays as it is.</summary>
    internal static string WindowsLongPath(string fullPath)
    {
        if (fullPath.StartsWith(@"\\?\", StringComparison.Ordinal)
            || fullPath.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            return fullPath;
        }

        return fullPath.StartsWith(@"\\", StringComparison.Ordinal)
            ? string.Concat(@"\\?\UNC\", fullPath.AsSpan(2))
            : @"\\?\" + fullPath;
    }

    [LibraryImport(
        Library, EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial SafeFileHandle CreateFile(
        string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [LibraryImport(Library, EntryPoint = "GetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetFileInformationByHandle(
        SafeFileHandle handle, out WindowsFileInformation information);

    [LibraryImport(Library, EntryPoint = "GetFileType")]
    internal static partial uint GetFileType(SafeFileHandle handle);
}

/// <summary>BY_HANDLE_FILE_INFORMATION (each FILETIME is two 32-bit halves, so nothing is padded).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct WindowsFileInformation
{
    public uint Attributes;
    public uint CreationTimeLow;
    public uint CreationTimeHigh;
    public uint LastAccessTimeLow;
    public uint LastAccessTimeHigh;
    public uint LastWriteTimeLow;
    public uint LastWriteTimeHigh;
    public uint VolumeSerialNumber;
    public uint SizeHigh;
    public uint SizeLow;
    public uint NumberOfLinks;
    public uint IndexHigh;
    public uint IndexLow;
}
