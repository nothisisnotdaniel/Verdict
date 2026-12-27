namespace Verdict.Core.Identity;

/// <summary>A refused key, peer card, peer or message. The message is a fixed text naming the failed check; it never
/// contains key bytes, peer text or a file path.</summary>
public sealed class IdentityException : Exception
{
    public IdentityException(string message)
        : base(message)
    {
    }
}
