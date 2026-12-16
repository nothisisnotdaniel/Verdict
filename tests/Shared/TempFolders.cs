using System.Diagnostics;

namespace Verdict.Tests.Shared;

/// <summary>Deletes a test temp folder that may hold a relay data folder (<c>relay.db</c>). Windows can hold the
/// SQLite file open for a moment after the relay host is disposed, so a locked delete is retried until the folder
/// is gone or a named limit passes; then the test fails with the folder path. One copy, linked into both test
/// projects.</summary>
internal static class TempFolders
{
    /// <summary>The default limit; the same 10 s as <c>Wait</c>/<c>Waits</c>, which this file cannot see.</summary>
    public static readonly TimeSpan BackgroundWorkLimit = TimeSpan.FromSeconds(10);

    public static void Delete(string path)
    {
        Delete(path, folder => Directory.Delete(folder, recursive: true), BackgroundWorkLimit);
    }

    /// <summary>Deletes <paramref name="path"/> with <paramref name="delete"/>, retrying an
    /// <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> until the folder is gone or
    /// <paramref name="limit"/> passes. A missing folder is a no-op; any other exception propagates at once. A path
    /// outside the system temp path is refused with an <see cref="ArgumentException"/> before anything runs.</summary>
    public static void Delete(string path, Action<string> delete, TimeSpan limit)
    {
        RefuseOutsideTempRoot(path);
        Stopwatch watch = Stopwatch.StartNew();
        SpinWait spin = default;
        while (Directory.Exists(path))
        {
            try
            {
                delete(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A file still open (Windows); retried below until the limit.
            }

            if (!Directory.Exists(path))
            {
                return;
            }

            if (watch.Elapsed > limit)
            {
                Assert.Fail($"Temp folder {path} still locked after {limit.TotalSeconds} s.");
            }

            spin.SpinOnce(sleep1Threshold: 10);
        }
    }

    /// <summary>Only a folder strictly inside the system temp path is ever deleted (defence in depth: every caller
    /// passes a Guid folder it created there).</summary>
    private static void RefuseOutsideTempRoot(string path)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()))
            + Path.DirectorySeparatorChar;
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || full.Length <= root.Length)
        {
            throw new ArgumentException("The folder to delete is not inside the system temp path.", nameof(path));
        }
    }
}
