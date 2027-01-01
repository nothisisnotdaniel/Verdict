using Verdict.Core.Identity;
using Verdict.Native;

namespace Verdict.Identity;

/// <summary>A lock on one kind of work in a data folder that two programs share (docs/identity.md, "Two apps, one
/// folder"): <see cref="Relay"/> for a poll of the relay, <see cref="Intake"/> for taking intake files. Like
/// <c>identity.lock</c> it is a lock on the open file and ends with its process. It is always taken before the
/// identity lock.</summary>
public sealed class FolderLock : IDisposable
{
    /// <summary>Held by the one program that polls the relay now.</summary>
    public const string Relay = "relay.lock";

    /// <summary>Held by the one program that takes intake files now.</summary>
    public const string Intake = "intake.lock";

    private readonly IdentityLock held;

    private FolderLock(IdentityLock held)
    {
        this.held = held;
    }

    /// <summary>One try for <paramref name="fileName"/> (<see cref="Relay"/> or <see cref="Intake"/>) in
    /// <paramref name="folder"/>; null when another holder has it. Throws <see cref="IdentityException"/> with a fixed
    /// text for a lock file that is a link, not a regular file, of another user or open to others.</summary>
    public static FolderLock? TryTake(string folder, string fileName)
    {
        return TryTake(folder, fileName, NativeFile.EffectiveUser(), NativePlatform.Current);
    }

    internal static FolderLock? TryTake(string folder, string fileName, uint? owner, NativePlatform platform)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        if (fileName is not (Relay or Intake))
        {
            throw new ArgumentException("The lock name is not known.", nameof(fileName));
        }

        OwnerOnlyFile.PrepareFolder(folder, owner, platform);
        IdentityLock? taken = IdentityLock.TryOnce(folder, fileName, owner, platform);
        return taken is null ? null : new FolderLock(taken);
    }

    public void Dispose()
    {
        held.Dispose();
    }
}
