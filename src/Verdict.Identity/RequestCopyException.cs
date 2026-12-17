namespace Verdict.Identity;

/// <summary>A save of <c>requests.json</c> stopped because the one-time copy of the older file
/// (<see cref="RequestStore.CopyFileName"/>) could not be written; <c>requests.json</c> was not touched and the copy
/// is tried again on the next save. The message is fixed: no path and no text of the failure behind it.
/// Deliberately not an <see cref="Verdict.Core.Identity.IdentityException"/> (sealed, in Core), so the desktop can
/// name the copy as the cause.</summary>
public sealed class RequestCopyException : Exception
{
    public RequestCopyException()
        : base("The backup copy of the request file could not be written, so the change was not saved.")
    {
    }
}
