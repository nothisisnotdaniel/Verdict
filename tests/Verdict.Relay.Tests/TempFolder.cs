namespace Verdict.Relay.Tests;

/// <summary>A fresh temp folder per test, deleted on dispose.</summary>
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
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // A file still open on Windows; the temp folder is cleaned by the OS later.
        }
        catch (UnauthorizedAccessException)
        {
            // As above.
        }
    }
}
