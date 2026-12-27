namespace Verdict.Core;

/// <summary>
/// A refused action on a decision request. The message is a fixed text naming the failed condition; it never
/// contains text from a participant. The request is unchanged when this is thrown.
/// </summary>
public sealed class DecisionException : Exception
{
    public DecisionException(string message)
        : base(message)
    {
    }
}
