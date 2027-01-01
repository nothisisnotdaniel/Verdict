using System.Security.Cryptography;
using Verdict.Core.Identity;
using Verdict.Native;

namespace Verdict.Identity;

/// <summary>Tells what a data folder is before anything opens it (docs/identity.md, "The folder check"). It only
/// reads: it creates no file or folder, changes no mode, takes no lock and never throws for what the folder holds.
/// <see cref="PeerStore"/> and the request service refuse by the same check.</summary>
public static class FolderCheck
{
    /// <summary>The message for a folder whose <c>requests.json</c> is needed by the check and cannot be opened
    /// (<see cref="FolderState.Unreadable"/>).</summary>
    public const string RequestFileNotOpened = "The request file could not be opened.";

    /// <summary>What <paramref name="folder"/> is now. A missing folder is a <see cref="FolderState.NewFolder"/> and
    /// stays missing. The answer can be old by the time it is used, so a program that opens the folder must still
    /// expect to be refused.</summary>
    public static FolderState Look(string folder)
    {
        return Find(folder, NativeFile.EffectiveUser(), NativePlatform.Current).State;
    }

    /// <param name="owner">The uid that must own the folder and its files; null on Windows.</param>
    internal static FolderFinding Find(string folder, uint? owner, NativePlatform platform)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        PeerBook? book;
        bool bothKeys;
        bool anyKey;
        try
        {
            if (!OwnerOnlyFile.IsDataFolder(folder, owner, platform))
            {
                return new FolderFinding(FolderState.NewFolder, null, HasContactsFile: false);
            }

            // The keys first: a first start writes the contacts file before either key, so a key that is there now
            // means that its contacts file must be there as well.
            bothKeys = HasKeys(folder, out anyKey);
            book = ReadContacts(folder, owner, platform, out int version);
            if (book is not null && version < PeerStore.Version)
            {
                return new FolderFinding(FolderState.NeedsUpdate, PeerStore.NeedsUpdate, HasContactsFile: true);
            }
        }
        catch (IdentityException error)
        {
            return new FolderFinding(FolderState.Unreadable, error.Message, HasContactsFile: null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new FolderFinding(
                FolderState.Unreadable, "The peer file could not be opened.", HasContactsFile: null);
        }

        if (book is not null && bothKeys)
        {
            return new FolderFinding(FolderState.Ready, null, HasContactsFile: true);
        }

        return book is null
            ? WithoutContactsFile(folder, anyKey, owner, platform)
            : WithoutKey(folder, book, owner, platform);
    }

    private static FolderFinding WithoutContactsFile(
        string folder, bool anyKey, uint? owner, NativePlatform platform)
    {
        if (!TrySigns(folder, owner, platform, out bool signs, out string? refusal))
        {
            return new FolderFinding(FolderState.Unreadable, refusal, HasContactsFile: false);
        }

        if (signs)
        {
            return new FolderFinding(
                FolderState.ContactsMissing, PeerStore.ContactsMissing, HasContactsFile: false);
        }

        return anyKey
            ? new FolderFinding(FolderState.NeedsUpdate, PeerStore.NeedsUpdate, HasContactsFile: false)
            : new FolderFinding(FolderState.NewFolder, null, HasContactsFile: false);
    }

    private static FolderFinding WithoutKey(string folder, PeerBook book, uint? owner, NativePlatform platform)
    {
        bool readable = TrySigns(folder, owner, platform, out bool signs, out string? refusal);
        if (readable && !signs && book.Peers.Count == 0 && book.Removed.Count == 0)
        {
            return new FolderFinding(FolderState.NewFolder, null, HasContactsFile: true);
        }

        // A first start beside this check may have written its keys, and a contact after them, since the first look.
        return HasKeys(folder, out _)
            ? new FolderFinding(FolderState.Ready, null, HasContactsFile: true)
            : new FolderFinding(FolderState.Unreadable, refusal ?? PeerStore.KeyMissing, HasContactsFile: true);
    }

    private static bool HasKeys(string folder, out bool any)
    {
        bool signing = OwnerOnlyFile.Exists(Path.Combine(folder, KeyStore.SigningFile));
        bool sealing = OwnerOnlyFile.Exists(Path.Combine(folder, KeyStore.SealingFile));
        any = signing || sealing;
        return signing && sealing;
    }

    /// <summary>The contacts of <c>peers.json</c>, read by the parser every load uses; null when there is no file. The
    /// keys are not read, so the book belongs to random keys: a card with the instance's own key is found only when
    /// the folder is opened.</summary>
    private static PeerBook? ReadContacts(string folder, uint? owner, NativePlatform platform, out int version)
    {
        version = 0;
        byte[]? bytes = PeerStore.ReadBytes(folder, owner, platform);
        return bytes is null ? null : PeerStore.Parse(NoIdentity(), bytes, out version);
    }

    /// <summary>An identity of random keys, for a book that needs no owner.</summary>
    internal static PublicIdentity NoIdentity()
    {
        return new PublicIdentity(
            "-",
            RandomNumberGenerator.GetBytes(PublicIdentity.KeyBytes),
            RandomNumberGenerator.GetBytes(PublicIdentity.KeyBytes));
    }

    /// <summary>Whether the folder shows that there were contacts: a copy of an older contacts file, or a request that
    /// went out or names someone. False (with the text) when <c>requests.json</c> is needed and cannot be
    /// read.</summary>
    private static bool TrySigns(
        string folder, uint? owner, NativePlatform platform, out bool signs, out string? refusal)
    {
        refusal = null;
        signs = OwnerOnlyFile.Exists(Path.Combine(folder, PeerStore.Version1FileName))
            || OwnerOnlyFile.Exists(Path.Combine(folder, PeerStore.Version2FileName));
        if (signs)
        {
            return true;
        }

        try
        {
            signs = new RequestStore(folder, owner, platform).PeekNamesContacts();
            return true;
        }
        catch (IdentityException error)
        {
            refusal = error.Message;
            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            refusal = RequestFileNotOpened;
            return false;
        }
    }
}

/// <summary>What <see cref="FolderCheck.Find"/> found.</summary>
/// <param name="Refusal">The fixed text for a program that may not open the folder; null for a new and a ready
/// one.</param>
/// <param name="HasContactsFile">Null when the folder or <c>peers.json</c> itself cannot be read.</param>
internal sealed record FolderFinding(FolderState State, string? Refusal, bool? HasContactsFile);
