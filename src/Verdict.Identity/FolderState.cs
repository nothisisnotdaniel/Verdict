namespace Verdict.Identity;

/// <summary>What <see cref="FolderCheck.Look"/> says about a data folder (docs/identity.md, "The folder
/// check").</summary>
public enum FolderState
{
    /// <summary>Nothing is there yet, or only what a first start that broke off left: opening it makes new keys and an
    /// empty contacts file.</summary>
    NewFolder,

    /// <summary>A contacts file of the current format and both keys: safe to open.</summary>
    Ready,

    /// <summary>An older Verdict wrote the folder: a contacts file of format 1 or 2, or keys without one. Verdict
    /// converts it on its next start; any other program must wait for that.</summary>
    NeedsUpdate,

    /// <summary>The contacts file is missing although the folder shows that there were contacts.</summary>
    ContactsMissing,

    /// <summary>The folder or a file the answer needs is unsafe, damaged or of a newer format, or a key is missing
    /// beside contacts.</summary>
    Unreadable,
}
