using System.Globalization;

namespace Verdict.Tests.Shared;

/// <summary>What a data folder holds, as text to compare: one line per entry, the folder itself included, with its
/// path, mode (macOS and Linux), write time and bytes. Two equal snapshots mean that nothing was created, removed,
/// written or narrowed between them.</summary>
internal static class FolderSnapshot
{
    /// <param name="but">File names to leave out (lock files a running service makes).</param>
    public static string[] Of(string folder, params string[] but)
    {
        if (!Directory.Exists(folder))
        {
            return ["missing"];
        }

        return new[] { folder }
            .Concat(Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories))
            .Where(path => !but.Contains(Path.GetFileName(path), StringComparer.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(path => Line(folder, path, ignoreTime: but.Length > 0 && Directory.Exists(path)))
            .ToArray();
    }

    private static string Line(string folder, string path, bool ignoreTime)
    {
        FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        string mode = OperatingSystem.IsWindows() ? "" : info.UnixFileMode.ToString();
        string time = ignoreTime ? "" : info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
        return string.Join(" | ", Path.GetRelativePath(folder, path), mode, time, Content(info));
    }

    private static string Content(FileSystemInfo info)
    {
        if (info.LinkTarget is { } target)
        {
            return "link to " + target;
        }

        if (info is DirectoryInfo)
        {
            return "folder";
        }

        try
        {
            using FileStream stream = new(
                info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            byte[] bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return Convert.ToHexString(bytes);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A lock file another holder has open without sharing (Windows), or a file nobody may read.
            return "not readable";
        }
    }
}
