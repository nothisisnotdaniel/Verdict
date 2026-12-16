using Verdict.Tests.Shared;

namespace Verdict.Relay.Tests;

/// <summary>A fresh temp folder per test, deleted on dispose (after the relay host that uses it) through
/// <see cref="TempFolders.Delete(string)"/>: a still locked file is retried, and a folder still locked after the
/// limit fails the test.</summary>
internal sealed class TempFolder : IDisposable
{
    public TempFolder()
    {
        string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "verdict-relay-tests");
        Path = System.IO.Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        TempFolders.Delete(Path);
    }
}
