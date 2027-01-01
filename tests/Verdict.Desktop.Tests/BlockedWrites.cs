using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Lets the writes of one file fail, as a full disk would, until they are allowed again. Temp files have
/// random names, so no file or folder placed in the data folder can block them.</summary>
internal static class BlockedWrites
{
    public static void Block(VerdictApp app, string fileName = RequestStore.FileName)
    {
        Block(app.Service.Store, fileName);
    }

    public static void Block(RequestStore store, string fileName = RequestStore.FileName)
    {
        store.BeforeWrite = Refuse(fileName);
    }

    public static void Block(SettingsStore store)
    {
        store.BeforeWrite = Refuse(SettingsStore.FileName);
    }

    public static void Block(PeerStore store, string fileName = PeerStore.FileName)
    {
        store.BeforeWrite = Refuse(fileName);
    }

    public static void Allow(VerdictApp app)
    {
        app.Service.Store.BeforeWrite = null;
    }

    private static Action<string> Refuse(string fileName)
    {
        return name =>
        {
            if (string.Equals(name, fileName, StringComparison.Ordinal))
            {
                throw new IOException("The disk refuses the write.");
            }
        };
    }
}
