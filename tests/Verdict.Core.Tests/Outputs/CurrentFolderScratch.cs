namespace Verdict.Core.Tests.Outputs;

/// <summary>Job 754: a scratch folder directly inside the current folder (the test output folder), for a test that
/// needs a relative path: the system temp path may be on another drive, so no relative path reaches it. The folder
/// is named by a new Guid; <see cref="Dispose"/> deletes exactly that folder with its content. It takes no path
/// from outside and never changes the current folder. The shared temp folder delete refuses this folder (it is
/// outside the system temp path), so a test uses this type instead.</summary>
internal sealed class CurrentFolderScratch : IDisposable
{
    public CurrentFolderScratch()
    {
        Name = "verdict-regular-file-" + Guid.NewGuid().ToString("N");
        FullPath = Path.Combine(Directory.GetCurrentDirectory(), Name);
        Directory.CreateDirectory(FullPath);
    }

    /// <summary>The folder's name, which is also its path relative to the current folder.</summary>
    public string Name { get; }

    public string FullPath { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(FullPath, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
            // Already gone (a second Dispose): nothing to delete.
        }
    }
}
