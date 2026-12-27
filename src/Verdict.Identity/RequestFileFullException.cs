namespace Verdict.Identity;

/// <summary>A save of <c>requests.json</c> refused because the file would be larger than the byte limit the caller
/// gave (<see cref="RequestStore.Save(IReadOnlyList{StoredRequest}, long)"/>); nothing was written. Deliberately not
/// an <see cref="Verdict.Core.Identity.IdentityException"/> or <see cref="IOException"/>: the desktop drops the
/// received message instead of keeping it on the relay as for a failed save.</summary>
public sealed class RequestFileFullException : Exception
{
    public RequestFileFullException()
        : base("The request file has no room for this change.")
    {
    }
}
