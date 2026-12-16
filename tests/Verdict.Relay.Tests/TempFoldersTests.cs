using Verdict.Tests.Shared;

namespace Verdict.Relay.Tests;

/// <summary>AC-6: this project compiles the shared <see cref="TempFolders"/> (the AC-1 case runs here too).</summary>
public sealed class TempFoldersTests
{
    [Fact]
    public void LockedDeleteIsRetriedUntilTheFolderIsGone()
    {
        string folder = Path.Combine(Path.GetTempPath(), "verdict-relay-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        int calls = 0;

        TempFolders.Delete(
            folder,
            path =>
            {
                calls++;
                if (calls <= 2)
                {
                    throw new IOException("locked");
                }

                Directory.Delete(path, recursive: true);
            },
            TempFolders.BackgroundWorkLimit);

        Assert.Equal(3, calls);
        Assert.False(Directory.Exists(folder));
    }
}
